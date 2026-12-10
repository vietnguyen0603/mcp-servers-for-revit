import { spawn } from "child_process";
import { createHash } from "crypto";
import {
  copyFileSync,
  createWriteStream,
  existsSync,
  mkdirSync,
  readFileSync,
  renameSync,
  rmSync,
  writeFileSync,
} from "fs";
import path from "path";
import { Readable } from "stream";
import type { ReadableStream as WebReadableStream } from "stream/web";
import { pipeline } from "stream/promises";
import { fileURLToPath } from "url";

export const DEFAULT_FEED_URL = "http://172.16.20.5/opencode-updates/mcp-revit/win/";
export const ASSET_NAME_PREFIX = "revit-mcp-win-x64-";
export const CHECK_INTERVAL_MS = 4 * 60 * 60 * 1000;
export const CHECK_TIMEOUT_MS = 5000;
export const DOWNLOAD_TIMEOUT_MS = 120_000;
export const APPLY_TIMEOUT_MS = 60_000;
export const STARTUP_CHECK_DELAY_MS = 30_000;

const PENDING_FILE = "pending.json";
const CHECKED_AT_FILE = "checked-at.json";
const SEMVER_PATTERN =
  /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$/;

export interface LatestYml {
  version: string;
  files: { url: string; sha512: string }[];
}

export interface UpdateAsset {
  version: string;
  url: string;
  sha512: string;
}

export interface PendingUpdate {
  version: string;
  sha512: string;
  path: string;
  stagedAt: number;
}

export interface UpdaterStatus {
  version: string;
  updateAvailable: boolean;
  stagedVersion: string | null;
  feedUrl: string;
  updaterEnabled: boolean;
}

export function errorMessage(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}

let cachedVersion: string | null = null;

// Stamped by scripts/build-exe.ts; dev falls back to package.json.
export function isPackaged(): boolean {
  return typeof (globalThis as { __REVIT_MCP_VERSION__?: unknown }).__REVIT_MCP_VERSION__ === "string";
}

function readPackageVersion(): string | null {
  try {
    let dir = path.dirname(fileURLToPath(import.meta.url));
    for (let depth = 0; depth < 6; depth++) {
      const candidate = path.join(dir, "package.json");
      if (existsSync(candidate)) {
        const parsed = JSON.parse(readFileSync(candidate, "utf8")) as { version?: unknown };
        return typeof parsed.version === "string" && parsed.version.trim() ? parsed.version.trim() : null;
      }
      const parent = path.dirname(dir);
      if (parent === dir) break;
      dir = parent;
    }
  } catch {
    // Compiled exe has no package.json next to the bundle.
  }
  return null;
}

export function getCurrentVersion(): string {
  if (cachedVersion) return cachedVersion;
  const stamped = (globalThis as { __REVIT_MCP_VERSION__?: unknown }).__REVIT_MCP_VERSION__;
  if (typeof stamped === "string" && stamped.trim()) {
    cachedVersion = stamped.trim();
    return cachedVersion;
  }
  cachedVersion = readPackageVersion() ?? "0.0.0";
  return cachedVersion;
}

export function normalizeFeedUrl(value: string): string {
  const url = new URL(value.trim());
  if (
    (url.protocol !== "http:" && url.protocol !== "https:") ||
    url.username ||
    url.password ||
    url.search ||
    url.hash
  ) {
    throw new Error("update server URL must use HTTP or HTTPS without credentials, query, or fragment");
  }
  return url.href.endsWith("/") ? url.href : `${url.href}/`;
}

export function resolveFeedUrl(env: NodeJS.ProcessEnv = process.env): string {
  const raw = env.REVIT_MCP_UPDATE_SERVER?.trim() || DEFAULT_FEED_URL;
  try {
    return normalizeFeedUrl(raw);
  } catch (error) {
    console.error(`[updater] ignoring invalid REVIT_MCP_UPDATE_SERVER "${raw}": ${errorMessage(error)}`);
    return "";
  }
}

export function isUpdaterEnabled(env: NodeJS.ProcessEnv = process.env): boolean {
  const value = env.REVIT_MCP_UPDATER?.trim().toLowerCase();
  return value !== "off" && value !== "false" && value !== "0";
}

export function parseLatestYml(content: string): LatestYml {
  const clean = (value: string) => value.trim().replace(/^['"]|['"]$/g, "");
  const version = clean(content.match(/^version:\s*([^\r\n]+)$/m)?.[1] ?? "");
  const files: LatestYml["files"] = [];
  const lines = content.split(/\r?\n/);
  for (const [index, line] of lines.entries()) {
    const url = line.match(/^\s+- url:\s*(.+)$/)?.[1];
    if (!url) continue;
    const end = lines.findIndex(
      (candidate, candidateIndex) => candidateIndex > index && /^\s+- url:/.test(candidate)
    );
    const sha512 = lines
      .slice(index + 1, end < 0 ? undefined : end)
      .find((candidate) => /^\s+sha512:\s*/.test(candidate));
    if (!sha512) continue;
    files.push({ url: clean(url), sha512: clean(sha512.replace(/^\s+sha512:\s*/, "")) });
  }
  if (!version) throw new Error("latest.yml is missing version");
  if (!files.length) throw new Error("latest.yml has no files with sha512");
  return { version, files };
}

export function isValidSemver(value: string): boolean {
  return SEMVER_PATTERN.test(value);
}

export function compareSemver(left: string, right: string): number {
  const parse = (value: string) => {
    const match = value.match(SEMVER_PATTERN);
    if (!match) throw new Error(`Invalid semantic version: ${value}`);
    return { core: match.slice(1, 4).map(Number), prerelease: match[4]?.split(".") ?? [] };
  };
  const a = parse(left);
  const b = parse(right);
  for (const index of [0, 1, 2]) {
    if (a.core[index] !== b.core[index]) return a.core[index] > b.core[index] ? 1 : -1;
  }
  if (!a.prerelease.length || !b.prerelease.length) {
    if (a.prerelease.length === b.prerelease.length) return 0;
    return a.prerelease.length ? -1 : 1;
  }
  const length = Math.max(a.prerelease.length, b.prerelease.length);
  for (let index = 0; index < length; index++) {
    const av = a.prerelease[index];
    const bv = b.prerelease[index];
    if (av === undefined || bv === undefined) return av === undefined ? -1 : 1;
    if (av === bv) continue;
    const an = /^\d+$/.test(av);
    const bn = /^\d+$/.test(bv);
    if (an && bn) return Number(av) > Number(bv) ? 1 : -1;
    if (an !== bn) return an ? -1 : 1;
    return av > bv ? 1 : -1;
  }
  return 0;
}

export function assetNameFor(version: string): string {
  return `${ASSET_NAME_PREFIX}${version}.exe`;
}

// Base64 SHA-512 is 64 bytes -> 88 chars ending in "==".
export function isValidSha512Base64(value: string): boolean {
  return /^[A-Za-z0-9+/]{86}==$/.test(value);
}

export function selectUpdateAsset(manifest: LatestYml): UpdateAsset {
  if (!isValidSemver(manifest.version)) {
    throw new Error(`latest.yml has invalid semver version "${manifest.version}"`);
  }
  const name = assetNameFor(manifest.version);
  const entry = manifest.files.find((file) => file.url === name);
  if (!entry) throw new Error(`latest.yml does not reference ${name}`);
  if (!entry.sha512 || !isValidSha512Base64(entry.sha512)) {
    throw new Error(`latest.yml has invalid sha512 for ${name}`);
  }
  return { version: manifest.version, url: name, sha512: entry.sha512 };
}

export function stateDir(env: NodeJS.ProcessEnv = process.env): string {
  return path.join(env.LOCALAPPDATA ?? env.HOME ?? ".", "revit-mcp", "updates");
}

function readJsonFile(file: string): Record<string, unknown> | null {
  try {
    const parsed = JSON.parse(readFileSync(file, "utf8"));
    return parsed && typeof parsed === "object" ? (parsed as Record<string, unknown>) : null;
  } catch {
    return null;
  }
}

function readPending(dir: string): PendingUpdate | null {
  const parsed = readJsonFile(path.join(dir, PENDING_FILE));
  if (!parsed) return null;
  const version = parsed.version;
  const sha512 = parsed.sha512;
  const stagedPath = parsed.path;
  if (
    typeof version !== "string" ||
    typeof sha512 !== "string" ||
    typeof stagedPath !== "string" ||
    !isValidSemver(version) ||
    !isValidSha512Base64(sha512) ||
    !stagedPath ||
    !existsSync(stagedPath)
  ) {
    return null;
  }
  return {
    version,
    sha512,
    path: stagedPath,
    stagedAt: typeof parsed.stagedAt === "number" ? parsed.stagedAt : 0,
  };
}

function writePending(dir: string, pending: PendingUpdate): void {
  mkdirSync(dir, { recursive: true });
  writeFileSync(path.join(dir, PENDING_FILE), JSON.stringify(pending, null, 2));
}

function clearPending(dir: string): void {
  rmSync(path.join(dir, PENDING_FILE), { force: true });
}

function readCheckedAt(dir: string): number {
  const parsed = readJsonFile(path.join(dir, CHECKED_AT_FILE));
  return typeof parsed?.checkedAt === "number" ? parsed.checkedAt : 0;
}

function writeCheckedAt(dir: string, at: number): void {
  try {
    mkdirSync(dir, { recursive: true });
    writeFileSync(path.join(dir, CHECKED_AT_FILE), JSON.stringify({ checkedAt: at }));
  } catch (error) {
    console.error(`[updater] could not persist checked-at: ${errorMessage(error)}`);
  }
}

interface DirState {
  lastCheckAt: number;
  asset: UpdateAsset | null;
}

const dirStates = new Map<string, DirState>();

function dirState(dir: string): DirState {
  let state = dirStates.get(dir);
  if (!state) {
    state = { lastCheckAt: 0, asset: null };
    dirStates.set(dir, state);
  }
  return state;
}

function sha512File(file: string): string {
  return createHash("sha512").update(readFileSync(file)).digest("base64");
}

export interface CheckOptions {
  feedUrl?: string;
  dir?: string;
  now?: number;
  force?: boolean;
  timeoutMs?: number;
  env?: NodeJS.ProcessEnv;
}

export interface CheckResult {
  available: boolean;
  asset: UpdateAsset | null;
  throttled: boolean;
}

export async function fetchLatestManifest(feedUrl: string, timeoutMs = CHECK_TIMEOUT_MS): Promise<LatestYml> {
  const response = await fetch(`${feedUrl}latest.yml`, {
    cache: "no-store",
    signal: AbortSignal.timeout(timeoutMs),
  });
  if (!response.ok) throw new Error(`latest.yml request failed: HTTP ${response.status}`);
  return parseLatestYml(await response.text());
}

export async function checkForUpdate(options: CheckOptions = {}): Promise<CheckResult> {
  const feedUrl = options.feedUrl ?? resolveFeedUrl();
  if (!feedUrl) return { available: false, asset: null, throttled: false };
  const dir = options.dir ?? stateDir();
  const now = options.now ?? Date.now();
  const state = dirState(dir);
  const last = Math.max(state.lastCheckAt, readCheckedAt(dir));
  if (!options.force && last > 0 && now - last < CHECK_INTERVAL_MS) {
    const cached = state.asset;
    return {
      available: cached != null && compareSemver(cached.version, getCurrentVersion()) > 0,
      asset: cached,
      throttled: true,
    };
  }

  let asset: UpdateAsset | null = null;
  try {
    asset = selectUpdateAsset(await fetchLatestManifest(feedUrl, options.timeoutMs));
  } finally {
    state.lastCheckAt = now;
    writeCheckedAt(dir, now);
  }
  state.asset = asset;
  return { available: compareSemver(asset.version, getCurrentVersion()) > 0, asset, throttled: false };
}

export interface StageOptions {
  feedUrl?: string;
  dir?: string;
  timeoutMs?: number;
}

export async function stageUpdate(asset: UpdateAsset, options: StageOptions = {}): Promise<PendingUpdate> {
  const feedUrl = options.feedUrl ?? resolveFeedUrl();
  if (!feedUrl) throw new Error("no valid feed URL configured");
  const dir = options.dir ?? stateDir();
  mkdirSync(dir, { recursive: true });
  const stagedPath = path.join(dir, asset.url);

  const existing = readPending(dir);
  if (existing?.version === asset.version && existing.sha512 === asset.sha512 && existsSync(stagedPath)) {
    return existing;
  }
  // A previous run crashed after download but before writing the marker.
  if (existsSync(stagedPath)) {
    if (sha512File(stagedPath) === asset.sha512) {
      const pending: PendingUpdate = {
        version: asset.version,
        sha512: asset.sha512,
        path: stagedPath,
        stagedAt: Date.now(),
      };
      writePending(dir, pending);
      return pending;
    }
    rmSync(stagedPath, { force: true });
  }

  const temporaryPath = `${stagedPath}.part-${process.pid}`;
  try {
    const response = await fetch(`${feedUrl}${asset.url}`, {
      cache: "no-store",
      signal: AbortSignal.timeout(options.timeoutMs ?? DOWNLOAD_TIMEOUT_MS),
    });
    if (!response.ok || !response.body) {
      throw new Error(`download of ${asset.url} failed: HTTP ${response.status}`);
    }
    const hash = createHash("sha512");
    await pipeline(
      Readable.fromWeb(response.body as unknown as WebReadableStream),
      async function* (chunks) {
        for await (const chunk of chunks) {
          hash.update(chunk as Buffer);
          yield chunk;
        }
      },
      createWriteStream(temporaryPath)
    );
    if (hash.digest("base64") !== asset.sha512) {
      throw new Error(`sha512 mismatch for ${asset.url}`);
    }
    rmSync(stagedPath, { force: true });
    renameSync(temporaryPath, stagedPath);
    const pending: PendingUpdate = {
      version: asset.version,
      sha512: asset.sha512,
      path: stagedPath,
      stagedAt: Date.now(),
    };
    writePending(dir, pending);
    return pending;
  } finally {
    rmSync(temporaryPath, { force: true });
  }
}

// Never throws; failures go to stderr only.
export async function maybeCheckAndStage(options: CheckOptions = {}): Promise<PendingUpdate | null> {
  const env = options.env ?? process.env;
  if (!isUpdaterEnabled(env)) return null;
  const feedUrl = options.feedUrl ?? resolveFeedUrl(env);
  if (!feedUrl) return null;
  const dir = options.dir ?? stateDir();
  try {
    const result = await checkForUpdate({ ...options, feedUrl, dir });
    const current = getCurrentVersion();
    if (!result.available || !result.asset) {
      const pending = readPending(dir);
      if (pending && compareSemver(pending.version, current) <= 0) {
        clearPending(dir);
        rmSync(pending.path, { force: true });
        console.error(`[updater] cleared stale staged update ${pending.version} (current ${current})`);
      }
      console.error(`[updater] up to date (${current})`);
      return null;
    }
    console.error(`[updater] update available: ${result.asset.version} (current ${current})`);
    const pending = await stageUpdate(result.asset, { feedUrl, dir });
    console.error(`[updater] staged ${pending.version} at ${pending.path}`);
    return pending;
  } catch (error) {
    console.error(`[updater] update check failed: ${errorMessage(error)}`);
    return null;
  }
}

export function getUpdaterStatus(env: NodeJS.ProcessEnv = process.env): UpdaterStatus {
  const version = getCurrentVersion();
  const dir = stateDir(env);
  const pending = readPending(dir);
  const cached = dirState(dir).asset;
  const cachedNewer = cached != null && compareSemver(cached.version, version) > 0;
  return {
    version,
    updateAvailable: pending != null || cachedNewer,
    stagedVersion: pending?.version ?? null,
    feedUrl: resolveFeedUrl(env),
    updaterEnabled: isUpdaterEnabled(env),
  };
}

function sleepSync(ms: number): void {
  Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, ms);
}

function isLockError(error: unknown): boolean {
  const code = (error as NodeJS.ErrnoException | undefined)?.code;
  return code === "EBUSY" || code === "EPERM" || code === "EACCES";
}

export interface ApplyUpdateIo {
  rename: typeof renameSync;
  copy: typeof copyFileSync;
}

const defaultApplyIo: ApplyUpdateIo = { rename: renameSync, copy: copyFileSync };

// revit-mcp --apply-update <staged> <target> [pending]; exit code only, never throws.
export function applyUpdateFiles(
  stagedPath: string,
  targetPath: string,
  pendingPath?: string,
  io: ApplyUpdateIo = defaultApplyIo
): number {
  const oldPath = `${targetPath}.old`;
  const deadline = Date.now() + APPLY_TIMEOUT_MS;
  try {
    if (existsSync(oldPath)) rmSync(oldPath, { force: true });
    if (existsSync(targetPath)) {
      // The running exe stays locked on Windows; retry until the parent exits.
      for (;;) {
        try {
          io.rename(targetPath, oldPath);
          break;
        } catch (error) {
          if (!isLockError(error) || Date.now() >= deadline) {
            console.error(`[updater] apply helper: ${targetPath} stayed locked for ${APPLY_TIMEOUT_MS}ms: ${errorMessage(error)}`);
            return 1;
          }
          sleepSync(1000);
        }
      }
    } else if (!existsSync(stagedPath)) {
      console.error(`[updater] apply helper: nothing to install (${stagedPath} missing)`);
      return 1;
    }
    try {
      installStaged(stagedPath, targetPath, io);
    } catch (error) {
      try {
        if (existsSync(oldPath)) io.rename(oldPath, targetPath);
      } catch {
        // Best effort; the staged exe is still on disk for a retry.
      }
      console.error(`[updater] apply helper: failed to install staged exe: ${errorMessage(error)}`);
      return 1;
    }
    rmSync(oldPath, { force: true });
    if (pendingPath) rmSync(pendingPath, { force: true });
    console.error(`[updater] applied update at ${targetPath}`);
    return 0;
  } catch (error) {
    console.error(`[updater] apply helper failed: ${errorMessage(error)}`);
    return 1;
  }
}

function installStaged(stagedPath: string, targetPath: string, io: ApplyUpdateIo): void {
  try {
    io.rename(stagedPath, targetPath);
  } catch (error) {
    if ((error as NodeJS.ErrnoException)?.code !== "EXDEV") throw error;
    // Cross-volume rename fails with EXDEV: copy instead, dropping the staged file only after the copy landed.
    io.copy(stagedPath, targetPath);
    rmSync(stagedPath, { force: true });
  }
}

export function runApplyUpdateCommand(argv: string[]): number {
  const index = argv.indexOf("--apply-update");
  const [stagedPath, targetPath, pendingPath] = argv.slice(index + 1);
  if (!stagedPath || !targetPath) {
    console.error("[updater] --apply-update requires <staged-exe> <target-exe> [pending.json]");
    return 2;
  }
  return applyUpdateFiles(stagedPath, targetPath, pendingPath);
}

// Dev runs under node.exe; only the packaged exe may replace itself.
export function spawnApplyHelper(pending: PendingUpdate, env: NodeJS.ProcessEnv = process.env): boolean {
  if (!isPackaged()) {
    console.error("[updater] not running from the packaged exe; the staged update is kept for the next packaged start");
    return false;
  }
  if (!existsSync(pending.path)) {
    console.error(`[updater] staged exe missing (${pending.path}); discarding pending update`);
    clearPending(stateDir(env));
    return false;
  }
  try {
    const child = spawn(
      process.execPath,
      ["--apply-update", pending.path, process.execPath, path.join(stateDir(env), PENDING_FILE)],
      { detached: true, stdio: "ignore", windowsHide: true }
    );
    child.unref();
    return true;
  } catch (error) {
    console.error(`[updater] failed to start apply helper: ${errorMessage(error)}`);
    return false;
  }
}

function spawnApplyHelperOnExit(): void {
  const dir = stateDir();
  const pending = readPending(dir);
  if (!pending) return;
  try {
    if (spawnApplyHelper(pending, process.env)) {
      console.error(`[updater] update to ${pending.version} will be applied after this server exits`);
    }
  } catch (error) {
    console.error(`[updater] could not schedule update: ${errorMessage(error)}`);
  }
}

let backgroundStarted = false;

// Unref'd timers only: tool serving is never delayed.
export function startBackgroundUpdateCheck(): void {
  if (backgroundStarted) return;
  backgroundStarted = true;
  if (!isUpdaterEnabled()) {
    if (process.env.REVIT_MCP_UPDATER?.trim()) {
      console.error("[updater] self-update disabled (REVIT_MCP_UPDATER=off)");
    }
    return;
  }
  process.on("exit", spawnApplyHelperOnExit);
  const timer = setTimeout(() => void maybeCheckAndStage(), STARTUP_CHECK_DELAY_MS);
  timer.unref();
  const interval = setInterval(() => void maybeCheckAndStage(), CHECK_INTERVAL_MS);
  interval.unref();
}

export async function runUpgradeCommand(): Promise<number> {
  if (!isUpdaterEnabled()) {
    console.error("[updater] self-update disabled (REVIT_MCP_UPDATER=off)");
    return 1;
  }
  const feedUrl = resolveFeedUrl();
  if (!feedUrl) {
    console.error("[updater] no valid update feed configured; nothing to do");
    return 1;
  }
  const current = getCurrentVersion();
  console.error(`[updater] current version ${current}, checking ${feedUrl}latest.yml`);
  try {
    const asset = selectUpdateAsset(await fetchLatestManifest(feedUrl));
    const comparison = compareSemver(asset.version, current);
    if (comparison < 0) {
      console.error(`[updater] feed has older ${asset.version}; refusing to downgrade ${current}`);
      return 0;
    }
    if (comparison === 0) {
      console.error(`[updater] already up to date (${current})`);
      return 0;
    }
    const pending = await stageUpdate(asset, { feedUrl });
    console.error(`[updater] staged ${asset.version} at ${pending.path}`);
    if (spawnApplyHelper(pending)) {
      console.error("[updater] helper started; the running exe will be swapped once it is unlocked");
    }
    return 0;
  } catch (error) {
    console.error(`[updater] upgrade failed: ${errorMessage(error)}`);
    return 1;
  }
}

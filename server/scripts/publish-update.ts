#!/usr/bin/env bun

import { spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const FEED_URL = "http://172.16.20.5/opencode-updates/mcp-revit/win/";
const SSH_ALIAS = "erp-server";
const REMOTE_DIR = "/home/viet/opencode-updates/mcp-revit/win";
const SERVER_DIR = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const REPO_DIR = path.resolve(SERVER_DIR, "..");
const ASSET_PREFIX = "revit-mcp-win-x64-";
const KEEP_RELEASES = 3;
const SEMVER = String.raw`(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?`;
const SEMVER_PATTERN = new RegExp(`^${SEMVER}$`);
const ASSET_PATTERN = new RegExp(`^${ASSET_PREFIX}(${SEMVER})\\.exe$`);
const ADDIN_PATTERN = new RegExp(`^mcp-servers-for-revit-(${SEMVER})-Revit(2021|2022|2023|2024|2025|2026)\\.zip$`);
function releaseVersion(name: string) {
    const exe = name.match(ASSET_PATTERN);
    if (exe) return name.slice(ASSET_PREFIX.length, -4);
    const zip = name.match(/^mcp-servers-for-revit-(.+)-Revit(?:2021|2022|2023|2024|2025|2026)\.zip$/);
    if (zip && ADDIN_PATTERN.test(name)) return zip[1];
    return undefined;
}

type LatestYml = {
    version: string;
    files: { url: string; sha512: string }[];
};

export function parseLatestYml(content: string): LatestYml {
    const clean = (value: string) => value.trim().replace(/^['"]|['"]$/g, "");
    const version = clean(content.match(/^version:\s*([^\r\n]+)$/m)?.[1] ?? "");
    const files: LatestYml["files"] = [];
    const lines = content.split(/\r?\n/);
    for (const [index, line] of lines.entries()) {
        const url = line.match(/^\s+- url:\s*(.+)$/)?.[1];
        if (!url) continue;
        const end = lines.findIndex(
            (candidate, candidateIndex) => candidateIndex > index && /^\s+- url:/.test(candidate),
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

export function compareSemver(left: string, right: string) {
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

export function assertNewerVersion(local: string, remote?: string, allowSame = false) {
    compareSemver(local, local);
    if (!remote) return;
    const comparison = compareSemver(local, remote);
    if (comparison < 0 || (comparison === 0 && !allowSame))
        throw new Error(`Refusing to publish ${local}: server already has ${remote}`);
}

export function assetName(version: string) {
    return `${ASSET_PREFIX}${version}.exe`;
}

export function sha512Base64(data: Uint8Array) {
    return createHash("sha512").update(data).digest("base64");
}

export function renderLatestYml(manifest: LatestYml) {
    const lines = [`version: ${manifest.version}`, "files:"];
    for (const file of manifest.files) {
        lines.push(`  - url: ${file.url}`, `    sha512: ${file.sha512}`);
    }
    return `${lines.join("\n")}\n`;
}

function readServerVersion() {
    const manifest = JSON.parse(fs.readFileSync(path.join(SERVER_DIR, "package.json"), "utf8")) as { version?: string };
    if (!manifest.version) throw new Error("server/package.json is missing version");
    return manifest.version;
}

async function readRemoteLatest(): Promise<LatestYml | undefined> {
    const response = await fetch(`${FEED_URL}latest.yml`, { cache: "no-store" });
    if (!response.ok && response.status !== 404)
        throw new Error(`Failed to read server latest.yml: ${response.status} ${response.statusText}`);
    if (response.status === 404) return undefined;
    return parseLatestYml(await response.text());
}

function run(command: string, args: string[], capture = false) {
    // execFileSync returns null under Bun 1.4 on Windows when stdout is inherited; spawnSync does not
    const result = spawnSync(command, args, {
        stdio: capture ? ["ignore", "pipe", "inherit"] : ["inherit", "ignore", "inherit"],
    });
    if (result.error) throw new Error(`Failed to run ${command}: ${result.error.message}`);
    if (result.status !== 0) throw new Error(`${command} exited with ${result.status ?? "signal"}`);
    return capture ? String(result.stdout ?? "") : "";
}

function pruneReleases() {
    const listing = run("ssh", [SSH_ALIAS, "find", REMOTE_DIR, "-maxdepth", "1", "-type", "f"], true).trim();
    const entries = listing
        .split(/\r?\n/)
        .filter(Boolean)
        .map((entry) => entry.slice(REMOTE_DIR.length + 1));
    const versions = [...new Set(entries.map(releaseVersion).filter(Boolean) as string[])]
        .sort((a, b) => compareSemver(b, a));
    const retained = new Set(versions.slice(0, KEEP_RELEASES));
    const obsolete = entries
        .filter((name) => {
            const version = releaseVersion(name);
            return version !== undefined && !retained.has(version);
        })
        .map((name) => `${REMOTE_DIR}/${name}`);
    if (obsolete.length) run("ssh", [SSH_ALIAS, "rm", "-f", "--", ...obsolete]);
}

export async function publishUpdate(flags: { dryRun?: boolean; noPublish?: boolean; allowSameVersion?: boolean } = {}) {
    const dryRun = flags.dryRun === true;
    const noPublish = flags.noPublish === true;
    const allowSameVersion = flags.allowSameVersion === true;

    const version = readServerVersion();
    const dist = path.join(SERVER_DIR, "dist");
    const exePath = path.join(dist, "revit-mcp.exe");
    if (!fs.existsSync(exePath)) throw new Error(`Missing ${exePath}; run "npm run build:exe" first`);
    const assets = [{ path: exePath, url: assetName(version) }];
    for (const year of [2021, 2022, 2023, 2024, 2025, 2026]) {
        const file = path.join(REPO_DIR, `dist-${version}`, `mcp-servers-for-revit-${version}-Revit${year}.zip`);
        if (!fs.existsSync(file)) throw new Error(`Missing ${file}; build the Revit add-in kit before publishing`);
        assets.push({ path: file, url: path.basename(file) });
    }
    const installerPath = path.join(path.dirname(fileURLToPath(import.meta.url)), "install.ps1");
    if (!fs.existsSync(installerPath)) throw new Error(`Missing ${installerPath}`);
    assets.push({ path: installerPath, url: "install.ps1" });
    const manifest: LatestYml = { version, files: assets.map((asset) => ({ url: asset.url, sha512: sha512Base64(fs.readFileSync(asset.path)) })) };
    const manifestYml = renderLatestYml(manifest);
    const manifestPath = path.join(dist, "latest.yml");

    console.log(`exe     : ${exePath}`);
    console.log(`version : ${version}`);
    console.log(`asset   : ${assetName(version)}`);
    console.log(`assets  : ${assets.map((asset) => asset.url).join(", ")}`);
    console.log(`feed    : ${FEED_URL}`);

    if (dryRun) {
        console.log(`--dry-run: would write ${manifestPath} with:`);
        console.log(manifestYml);
        let remote: LatestYml | undefined;
        let reachable = true;
        try {
            remote = await readRemoteLatest();
        } catch (error) {
            reachable = false;
            console.log(`--dry-run: could not read the remote feed (${(error as Error).message}); version guard not checked`);
        }
        if (reachable) {
            console.log(
                remote
                    ? `--dry-run: remote latest.yml is at ${remote.version}`
                    : "--dry-run: remote latest.yml not found; this would be the first publish",
            );
            if (remote) assertNewerVersion(version, remote.version, allowSameVersion);
        }
        console.log("--dry-run: planned steps (nothing written, nothing uploaded):");
        console.log(`  1. write ${manifestPath}`);
        console.log(`  2. ssh ${SSH_ALIAS} mkdir -p ${REMOTE_DIR}`);
        assets.forEach((asset, index) => console.log(`  ${index + 3}. scp ${asset.path} ${SSH_ALIAS}:${REMOTE_DIR}/.${asset.url}.upload-<pid>-<time> then mv atomically`));
        console.log(`  ${assets.length + 3}. scp ${manifestPath} ${SSH_ALIAS}:${REMOTE_DIR}/.latest.yml.upload-<pid>-<time> then mv latest.yml last`);
        console.log(`  ${assets.length + 4}. prune ${REMOTE_DIR} to newest ${KEEP_RELEASES} versions of exe and add-in zips`);
        return;
    }

    fs.writeFileSync(manifestPath, manifestYml);
    const verified = parseLatestYml(fs.readFileSync(manifestPath, "utf8"));
    if (verified.version !== version || verified.files.length !== manifest.files.length || verified.files.some((file, index) => file.url !== manifest.files[index].url || file.sha512 !== manifest.files[index].sha512))
        throw new Error(`Generated ${manifestPath} does not round-trip`);
    console.log(`Wrote ${manifestPath}`);

    if (noPublish) {
        console.log("--no-publish: local artifacts verified; nothing uploaded");
        return;
    }

    const remote = await readRemoteLatest();
    if (remote) console.log(`Remote latest.yml is at ${remote.version}`);
    assertNewerVersion(version, remote?.version, allowSameVersion);

    const suffix = `.upload-${process.pid}-${Date.now()}`;
    run("ssh", [SSH_ALIAS, "mkdir", "-p", REMOTE_DIR]);
    for (const asset of assets) {
        const temporary = `${REMOTE_DIR}/.${asset.url}${suffix}`;
        run("scp", [asset.path, `${SSH_ALIAS}:${temporary}`]);
        run("ssh", [SSH_ALIAS, "mv", "--", temporary, `${REMOTE_DIR}/${asset.url}`]);
    }

    const manifestTemporary = `${REMOTE_DIR}/.latest.yml${suffix}`;
    run("scp", [manifestPath, `${SSH_ALIAS}:${manifestTemporary}`]);
    run("ssh", [SSH_ALIAS, "mv", "--", manifestTemporary, `${REMOTE_DIR}/latest.yml`]);

    pruneReleases();
    console.log(`Published ${version} to ${FEED_URL}`);
}

function parseFlags(argv: string[]) {
    const flags = { dryRun: false, noPublish: false, allowSameVersion: false };
    for (const arg of argv) {
        if (arg === "--dry-run") flags.dryRun = true;
        else if (arg === "--no-publish") flags.noPublish = true;
        else if (arg === "--allow-same-version") flags.allowSameVersion = true;
        else throw new Error(`Unknown argument: ${arg}`);
    }
    if (flags.dryRun && flags.noPublish) throw new Error("--dry-run and --no-publish are mutually exclusive");
    return flags;
}

if (import.meta.main) await publishUpdate(parseFlags(process.argv.slice(2)));

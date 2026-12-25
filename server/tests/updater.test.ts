import { createHash } from "crypto";
import {
  copyFileSync,
  existsSync,
  mkdtempSync,
  readdirSync,
  readFileSync,
  renameSync,
  rmSync,
  writeFileSync,
} from "fs";
import { tmpdir } from "os";
import path from "path";
import { fileURLToPath } from "url";
import { afterEach, describe, expect, it, vi } from "vitest";
import {
  DEFAULT_FEED_URL,
  applyUpdateFiles,
  assetNameFor,
  checkForUpdate,
  compareSemver,
  fetchLatestManifest,
  getCurrentVersion,
  isValidSemver,
  isValidSha512Base64,
  isUpdaterEnabled,
  maybeCheckAndStage,
  normalizeFeedUrl,
  parseLatestYml,
  resolveFeedUrl,
  runApplyUpdateCommand,
  selectUpdateAsset,
  stateDir,
  stageUpdate,
  type ApplyUpdateIo,
} from "../src/updater.js";

const HOUR = 60 * 60 * 1000;

function tempDir(): string {
  return mkdtempSync(path.join(tmpdir(), "revit-updater-"));
}

const latestYml = (version: string, sha512: string) =>
  [
    `version: ${version}`,
    "",
    "files:",
    `  - url: ${assetNameFor(version)}`,
    "    sha512: abcdef+/==",
    "    size: 123",
    `  - url: ${assetNameFor(version)}.blockmap`,
    "    sha512: deadbeef==",
    "",
  ].join("\n");

afterEach(() => {
  vi.unstubAllGlobals();
});

describe("parseLatestYml", () => {
  it("parses the electron-builder manifest leniently", () => {
    const manifest = parseLatestYml(latestYml("1.9.0", "abcdef+/=="));
    expect(manifest.version).toBe("1.9.0");
    expect(manifest.files).toEqual([
      { url: assetNameFor("1.9.0"), sha512: "abcdef+/==" },
      { url: `${assetNameFor("1.9.0")}.blockmap`, sha512: "deadbeef==" },
    ]);
  });

  it("strips quotes and handles CRLF", () => {
    const manifest = parseLatestYml('version: "1.2.3"\r\nfiles:\r\n  - url: \'x.exe\'\r\n    sha512: "a=="\r\n');
    expect(manifest.version).toBe("1.2.3");
    expect(manifest.files[0]).toEqual({ url: "x.exe", sha512: "a==" });
  });

  it("rejects a manifest without version or without files", () => {
    expect(() => parseLatestYml("files:\n  - url: a.exe\n    sha512: a==")).toThrow("missing version");
    expect(() => parseLatestYml("version: 1.0.0\nfiles: []")).toThrow("no files with sha512");
    expect(() => parseLatestYml("version: 1.0.0")).toThrow("no files with sha512");
  });
});

describe("compareSemver", () => {
  it("orders core numbers numerically", () => {
    expect(compareSemver("1.2.3", "1.2.3")).toBe(0);
    expect(compareSemver("1.2.3", "1.10.0")).toBe(-1);
    expect(compareSemver("2.0.0", "1.99.99")).toBe(1);
  });

  it("orders prereleases per semver", () => {
    expect(compareSemver("1.0.0-alpha", "1.0.0")).toBe(-1);
    expect(compareSemver("1.0.0-alpha", "1.0.0-alpha.1")).toBe(-1);
    expect(compareSemver("1.0.0-alpha.1", "1.0.0-beta")).toBe(-1);
    expect(compareSemver("1.0.0-beta", "1.0.0-alpha.1")).toBe(1);
    expect(compareSemver("1.0.0-2", "1.0.0-10")).toBe(-1);
    expect(compareSemver("1.0.0-alpha", "1.0.0-alpha")).toBe(0);
  });

  it("ignores build metadata and rejects invalid versions", () => {
    expect(compareSemver("1.0.0+build.5", "1.0.0")).toBe(0);
    expect(() => compareSemver("1.0", "1.0.0")).toThrow();
    expect(() => compareSemver("01.2.3", "1.2.3")).toThrow();
    expect(isValidSemver("1.4.0")).toBe(true);
    expect(isValidSemver("1.4.0-beta.2")).toBe(true);
    expect(isValidSemver("latest")).toBe(false);
  });
});

describe("feed URL handling", () => {
  it("normalizes http/https URLs with a trailing slash", () => {
    expect(normalizeFeedUrl("http://172.16.20.5/opencode-updates/mcp-revit/win")).toBe(
      "http://172.16.20.5/opencode-updates/mcp-revit/win/"
    );
    expect(normalizeFeedUrl(" https://feed.example/updates/ ")).toBe("https://feed.example/updates/");
    expect(DEFAULT_FEED_URL).toBe("http://172.16.20.5/opencode-updates/mcp-revit/win/");
  });

  it("rejects credentials, query, fragment and other protocols", () => {
    expect(() => normalizeFeedUrl("http://user:pass@host/feed/")).toThrow();
    expect(() => normalizeFeedUrl("http://host/feed/?q=1")).toThrow();
    expect(() => normalizeFeedUrl("http://host/feed/#frag")).toThrow();
    expect(() => normalizeFeedUrl("ftp://host/feed/")).toThrow();
  });

  it("uses the default feed unless REVIT_MCP_UPDATE_SERVER overrides it", () => {
    expect(resolveFeedUrl({})).toBe(DEFAULT_FEED_URL);
    expect(resolveFeedUrl({ REVIT_MCP_UPDATE_SERVER: "https://other.example/feed" })).toBe(
      "https://other.example/feed/"
    );
    expect(resolveFeedUrl({ REVIT_MCP_UPDATE_SERVER: "   " })).toBe(DEFAULT_FEED_URL);
  });

  it("disables network activity for an invalid override and logs to stderr", () => {
    const errors = vi.spyOn(console, "error").mockImplementation(() => {});
    expect(resolveFeedUrl({ REVIT_MCP_UPDATE_SERVER: "http://user@host/feed/" })).toBe("");
    expect(errors).toHaveBeenCalledOnce();
    expect(errors.mock.calls[0][0]).toContain("REVIT_MCP_UPDATE_SERVER");
  });
});

describe("kill switch", () => {
  it("accepts off/false/0 in any case and enables everything else", () => {
    expect(isUpdaterEnabled({})).toBe(true);
    expect(isUpdaterEnabled({ REVIT_MCP_UPDATER: "on" })).toBe(true);
    expect(isUpdaterEnabled({ REVIT_MCP_UPDATER: "off" })).toBe(false);
    expect(isUpdaterEnabled({ REVIT_MCP_UPDATER: " OFF " })).toBe(false);
    expect(isUpdaterEnabled({ REVIT_MCP_UPDATER: "False" })).toBe(false);
    expect(isUpdaterEnabled({ REVIT_MCP_UPDATER: "0" })).toBe(false);
  });
});

describe("manifest validation", () => {
  const sha512 = createHash("sha512").update("payload").digest("base64");

  it("accepts a manifest that matches the frozen asset contract", () => {
    const manifest = parseLatestYml(
      `version: 1.5.0\nfiles:\n  - url: ${assetNameFor("1.5.0")}\n    sha512: ${sha512}\n`
    );
    const asset = selectUpdateAsset(manifest);
    expect(asset).toEqual({ version: "1.5.0", url: assetNameFor("1.5.0"), sha512 });
  });

  it("rejects non-semver versions, wrong asset names and invalid digests", () => {
    const goodSha = createHash("sha512").update("x").digest("base64");
    expect(() =>
      selectUpdateAsset({ version: "not-semver", files: [{ url: assetNameFor("not-semver"), sha512: goodSha }] })
    ).toThrow("invalid semver");
    expect(() =>
      selectUpdateAsset({ version: "1.5.0", files: [{ url: "evil-1.5.0.exe", sha512: goodSha }] })
    ).toThrow(`latest.yml does not reference ${assetNameFor("1.5.0")}`);
    expect(() =>
      selectUpdateAsset({ version: "1.5.0", files: [{ url: assetNameFor("1.6.0"), sha512: goodSha }] })
    ).toThrow();
    expect(() =>
      selectUpdateAsset({ version: "1.5.0", files: [{ url: assetNameFor("1.5.0"), sha512: "tooshort" }] })
    ).toThrow("invalid sha512");
    expect(() =>
      selectUpdateAsset({ version: "1.5.0", files: [{ url: assetNameFor("1.5.0"), sha512: "" }] })
    ).toThrow("invalid sha512");
  });

  it("validates the base64 sha512 shape", () => {
    expect(isValidSha512Base64(createHash("sha512").update("x").digest("base64"))).toBe(true);
    expect(isValidSha512Base64(createHash("sha256").update("x").digest("base64"))).toBe(false);
    expect(isValidSha512Base64("a".repeat(88))).toBe(false);
  });
});

describe("checkForUpdate", () => {
  const sha512 = createHash("sha512").update("payload").digest("base64");
  const manifestFor = (version: string) =>
    `version: ${version}\nfiles:\n  - url: ${assetNameFor(version)}\n    sha512: ${sha512}\n`;

  it("reports a strictly newer feed version and never a downgrade", async () => {
    const dir = tempDir();
    try {
      vi.stubGlobal(
        "fetch",
        vi.fn(async () => new Response(manifestFor("99.0.0"), { status: 200 }))
      );
      const newer = await checkForUpdate({ feedUrl: DEFAULT_FEED_URL, dir });
      expect(newer.available).toBe(true);
      expect(newer.asset?.version).toBe("99.0.0");

      vi.stubGlobal(
        "fetch",
        vi.fn(async () => new Response(manifestFor("1.4.0"), { status: 200 }))
      );
      const older = await checkForUpdate({ feedUrl: DEFAULT_FEED_URL, dir, force: true });
      expect(older.available).toBe(false);
      expect(older.asset?.version).toBe("1.4.0");
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });

  it("throttles repeat checks to 4h and reuses the cached answer", async () => {
    const dir = tempDir();
    try {
      const fetchMock = vi.fn(async () => new Response(manifestFor("99.0.0"), { status: 200 }));
      vi.stubGlobal("fetch", fetchMock);
      const first = await checkForUpdate({ feedUrl: DEFAULT_FEED_URL, dir, now: 1_000 });
      expect(first.available).toBe(true);
      expect(fetchMock).toHaveBeenCalledOnce();

      vi.stubGlobal("fetch", vi.fn(async () => new Response(manifestFor("2.0.0"), { status: 200 })));
      const throttled = await checkForUpdate({ feedUrl: DEFAULT_FEED_URL, dir, now: 1_000 + 3 * HOUR });
      expect(throttled.throttled).toBe(true);
      expect(throttled.asset?.version).toBe("99.0.0");

      const afterFourHours = await checkForUpdate({ feedUrl: DEFAULT_FEED_URL, dir, now: 1_000 + 4 * HOUR });
      expect(afterFourHours.throttled).toBe(false);
      expect(afterFourHours.asset?.version).toBe("2.0.0");
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });

  it("persists checked-at so restarts reuse the throttle", async () => {
    const dir = tempDir();
    try {
      vi.stubGlobal(
        "fetch",
        vi.fn(async () => new Response(manifestFor("1.5.0"), { status: 200 }))
      );
      await checkForUpdate({ feedUrl: DEFAULT_FEED_URL, dir, now: 5_000 });
      const persisted = JSON.parse(readFileSync(path.join(dir, "checked-at.json"), "utf8")) as {
        checkedAt: number;
      };
      expect(persisted.checkedAt).toBe(5_000);

      vi.stubGlobal(
        "fetch",
        vi.fn(async () => new Response(manifestFor("2.0.0"), { status: 200 }))
      );
      const throttled = await checkForUpdate({ feedUrl: DEFAULT_FEED_URL, dir, now: 5_000 + HOUR });
      expect(throttled.throttled).toBe(true);
      expect(throttled.asset?.version).toBe("1.5.0");
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });

  it("throws on HTTP errors but still persists the attempt", async () => {
    const dir = tempDir();
    try {
      vi.stubGlobal("fetch", vi.fn(async () => new Response("nope", { status: 500 })));
      await expect(checkForUpdate({ feedUrl: DEFAULT_FEED_URL, dir, now: 7_000 })).rejects.toThrow("HTTP 500");
      const persisted = JSON.parse(readFileSync(path.join(dir, "checked-at.json"), "utf8")) as {
        checkedAt: number;
      };
      expect(persisted.checkedAt).toBe(7_000);
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });
});

describe("stageUpdate", () => {
  const payload = Buffer.from("fake revit-mcp exe payload");
  const sha512 = createHash("sha512").update(payload).digest("base64");
  const asset = { version: "1.5.0", url: assetNameFor("1.5.0"), sha512 };

  function stubDownload(body: Buffer | string = payload, status = 200) {
    vi.stubGlobal(
      "fetch",
      vi.fn(async () => new Response(body, { status }))
    );
  }

  it("downloads to the update dir, verifies sha512 and writes pending.json", async () => {
    const dir = tempDir();
    try {
      stubDownload();
      const pending = await stageUpdate(asset, { feedUrl: DEFAULT_FEED_URL, dir });
      expect(pending).toMatchObject({ version: "1.5.0", sha512, path: path.join(dir, asset.url) });
      expect(readFileSync(pending.path)).toEqual(payload);
      expect(JSON.parse(readFileSync(path.join(dir, "pending.json"), "utf8"))).toMatchObject({
        version: "1.5.0",
        sha512,
      });
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });

  it("cleans up partial downloads and fails on digest mismatch", async () => {
    const dir = tempDir();
    try {
      stubDownload(Buffer.from("corrupted"));
      await expect(stageUpdate(asset, { feedUrl: DEFAULT_FEED_URL, dir })).rejects.toThrow("sha512 mismatch");
      expect(existsSync(path.join(dir, asset.url))).toBe(false);
      expect(readdirSync(dir).filter((name) => name.includes(".part"))).toEqual([]);

      stubDownload("x", 404);
      await expect(stageUpdate(asset, { feedUrl: DEFAULT_FEED_URL, dir })).rejects.toThrow("HTTP 404");
      expect(existsSync(path.join(dir, asset.url))).toBe(false);
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });

  it("reuses a staged exe whose digest already matches", async () => {
    const dir = tempDir();
    try {
      stubDownload();
      const first = await stageUpdate(asset, { feedUrl: DEFAULT_FEED_URL, dir });
      const fetchMock = vi.fn(async () => new Response(payload, { status: 200 }));
      vi.stubGlobal("fetch", fetchMock);
      const second = await stageUpdate(asset, { feedUrl: DEFAULT_FEED_URL, dir });
      expect(second.path).toBe(first.path);
      expect(fetchMock).not.toHaveBeenCalled();
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });
});

describe("maybeCheckAndStage", () => {
  const payload = Buffer.from("fake revit-mcp exe payload");
  const sha512 = createHash("sha512").update(payload).digest("base64");

  it("stages a newer version end to end and stays silent on failures", async () => {
    const dir = tempDir();
    try {
      const errors = vi.spyOn(console, "error").mockImplementation(() => {});
      vi.stubGlobal(
        "fetch",
        vi.fn(async (url: string) => {
          if (url.endsWith("latest.yml")) {
            return new Response(
              `version: 99.0.0\nfiles:\n  - url: ${assetNameFor("99.0.0")}\n    sha512: ${sha512}\n`,
              { status: 200 }
            );
          }
          return new Response(payload, { status: 200 });
        })
      );
      const pending = await maybeCheckAndStage({ feedUrl: DEFAULT_FEED_URL, dir, force: true });
      expect(pending?.version).toBe("99.0.0");
      expect(existsSync(pending!.path)).toBe(true);

      vi.stubGlobal("fetch", vi.fn(async () => new Response("boom", { status: 500 })));
      const failed = await maybeCheckAndStage({ feedUrl: DEFAULT_FEED_URL, dir, force: true, now: 10_000 });
      expect(failed).toBeNull();
      expect(errors).toHaveBeenCalled();
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });

  it("does nothing when disabled by the kill switch", async () => {
    const errors = vi.spyOn(console, "error").mockImplementation(() => {});
    const fetchMock = vi.fn();
    vi.stubGlobal("fetch", fetchMock);
    const pending = await maybeCheckAndStage({
      feedUrl: DEFAULT_FEED_URL,
      dir: tempDir(),
      force: true,
      env: { REVIT_MCP_UPDATER: "off" },
    });
    expect(pending).toBeNull();
    expect(fetchMock).not.toHaveBeenCalled();
    expect(errors).not.toHaveBeenCalled();
  });
});

describe("apply helper", () => {
  it("swaps the staged exe in and removes the pending marker", () => {
    const dir = tempDir();
    try {
      const target = path.join(dir, "revit-mcp.exe");
      const staged = path.join(dir, "staged.exe");
      const pending = path.join(dir, "pending.json");
      writeFileSync(target, "old");
      writeFileSync(staged, "new");
      writeFileSync(pending, "{}");
      const errors = vi.spyOn(console, "error").mockImplementation(() => {});
      expect(runApplyUpdateCommand(["--apply-update", staged, target, pending])).toBe(0);
      expect(readFileSync(target, "utf8")).toBe("new");
      expect(existsSync(`${target}.old`)).toBe(false);
      expect(existsSync(pending)).toBe(false);
      expect(errors).toHaveBeenCalled();
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });

  it("rolls back when the staged exe is missing and rejects bad arguments", () => {
    const dir = tempDir();
    try {
      const target = path.join(dir, "revit-mcp.exe");
      const pending = path.join(dir, "pending.json");
      writeFileSync(target, "old");
      writeFileSync(pending, "{}");
      const errors = vi.spyOn(console, "error").mockImplementation(() => {});
      expect(applyUpdateFiles(path.join(dir, "missing.exe"), target, pending)).toBe(1);
      expect(readFileSync(target, "utf8")).toBe("old");
      expect(existsSync(`${target}.old`)).toBe(false);
      expect(runApplyUpdateCommand(["--apply-update"])).toBe(2);
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });

  it("falls back to copy when the staged exe is on another volume (EXDEV)", () => {
    const dir = tempDir();
    try {
      const target = path.join(dir, "revit-mcp.exe");
      const staged = path.join(dir, "staged.exe");
      const pending = path.join(dir, "pending.json");
      writeFileSync(target, "old");
      writeFileSync(staged, "new");
      writeFileSync(pending, "{}");
      const io: ApplyUpdateIo = {
        rename: (from, to) => {
          if (from === staged) throw Object.assign(new Error("cross-device link"), { code: "EXDEV" });
          renameSync(from, to);
        },
        copy: (from, to) => copyFileSync(from, to),
      };
      const errors = vi.spyOn(console, "error").mockImplementation(() => {});
      expect(applyUpdateFiles(staged, target, pending, io)).toBe(0);
      expect(readFileSync(target, "utf8")).toBe("new");
      expect(existsSync(staged)).toBe(false);
      expect(existsSync(`${target}.old`)).toBe(false);
      expect(existsSync(pending)).toBe(false);
      expect(errors).toHaveBeenCalled();
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });

  it("retains the staged exe and restores the old one when the cross-volume copy fails", () => {
    const dir = tempDir();
    try {
      const target = path.join(dir, "revit-mcp.exe");
      const staged = path.join(dir, "staged.exe");
      const pending = path.join(dir, "pending.json");
      writeFileSync(target, "old");
      writeFileSync(staged, "new");
      writeFileSync(pending, "{}");
      const io: ApplyUpdateIo = {
        rename: (from, to) => {
          if (from === staged) throw Object.assign(new Error("cross-device link"), { code: "EXDEV" });
          renameSync(from, to);
        },
        copy: () => {
          throw Object.assign(new Error("disk full"), { code: "EIO" });
        },
      };
      const errors = vi.spyOn(console, "error").mockImplementation(() => {});
      expect(applyUpdateFiles(staged, target, pending, io)).toBe(1);
      expect(readFileSync(target, "utf8")).toBe("old");
      expect(existsSync(`${target}.old`)).toBe(false);
      expect(existsSync(staged)).toBe(true);
      expect(existsSync(pending)).toBe(true);
      expect(errors).toHaveBeenCalled();
    } finally {
      rmSync(dir, { recursive: true, force: true });
    }
  });
});

describe("state dir and version", () => {
  it("resolves the update dir under LOCALAPPDATA with a HOME fallback", () => {
    expect(stateDir({ LOCALAPPDATA: "C:/Users/x/AppData/Local" })).toBe(
      path.join("C:/Users/x/AppData/Local", "revit-mcp", "updates")
    );
    expect(stateDir({ HOME: "/home/x" })).toBe(path.join("/home/x", "revit-mcp", "updates"));
    expect(stateDir({})).toBe(path.join(".", "revit-mcp", "updates"));
  });

  it("reports the package version in dev", () => {
    const pkg = JSON.parse(
      readFileSync(path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../package.json"), "utf8")
    ) as { version: string };
    expect(getCurrentVersion()).toBe(pkg.version);
  });
});

describe("fetchLatestManifest", () => {
  it("fetches and parses latest.yml from the feed", async () => {
    const manifest = latestYml("1.9.0", "abcdef+/==");
    vi.stubGlobal(
      "fetch",
      vi.fn(async () => new Response(manifest, { status: 200 }))
    );
    expect(await fetchLatestManifest(DEFAULT_FEED_URL)).toEqual(parseLatestYml(manifest));
  });
});

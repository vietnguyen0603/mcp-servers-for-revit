import { describe, expect, it } from "vitest";
import { assetName, assertNewerVersion, compareSemver, parseLatestYml, renderLatestYml, sha512Base64 } from "./publish-update";

describe("parseLatestYml", () => {
  it("reads version and file hashes", () => {
    expect(
      parseLatestYml(`version: 1.4.0
files:
  - url: revit-mcp-win-x64-1.4.0.exe
    sha512: abc123
    size: 42
path: revit-mcp-win-x64-1.4.0.exe
sha512: abc123
releaseDate: '2026-12-10T00:00:00.000Z'
`),
    ).toEqual({
      version: "1.4.0",
      files: [{ url: "revit-mcp-win-x64-1.4.0.exe", sha512: "abc123" }],
    });
  });

  it("rejects incomplete metadata", () => {
    expect(() => parseLatestYml("version: 1.0.0\nfiles: []\n")).toThrow("no files");
    expect(() => parseLatestYml("files:\n  - url: a.exe\n    sha512: abc\n")).toThrow("missing version");
  });
});

describe("version guard", () => {
  it("uses semantic rather than lexical ordering", () => {
    expect(compareSemver("1.10.0", "1.9.9")).toBe(1);
    expect(compareSemver("2.0.0-beta.2", "2.0.0-beta.11")).toBe(-1);
    expect(compareSemver("2.0.0", "2.0.0-rc.1")).toBe(1);
  });

  it("allows first and strictly newer releases", () => {
    expect(() => assertNewerVersion("1.0.0")).not.toThrow();
    expect(() => assertNewerVersion("1.0.1", "1.0.0")).not.toThrow();
    expect(() => assertNewerVersion("1.0.0", "1.0.0", true)).not.toThrow();
  });

  it("rejects equal, older, and invalid releases", () => {
    expect(() => assertNewerVersion("1.0.0", "1.0.0")).toThrow("already has");
    expect(() => assertNewerVersion("0.9.0", "1.0.0")).toThrow("already has");
    expect(() => assertNewerVersion("1.0", "1.0.0")).toThrow("Invalid semantic version");
  });
});

describe("latest.yml generation", () => {
  it("names the asset revit-mcp-win-x64-<version>.exe", () => {
    expect(assetName("1.4.0")).toBe("revit-mcp-win-x64-1.4.0.exe");
  });

  it("emits the frozen feed contract shape", () => {
    expect(
      renderLatestYml({ version: "1.4.0", files: [{ url: assetName("1.4.0"), sha512: "abc123" }] }),
    ).toBe("version: 1.4.0\nfiles:\n  - url: revit-mcp-win-x64-1.4.0.exe\n    sha512: abc123\n");
  });

  it("round-trips through parseLatestYml", () => {
    const manifest = {
      version: "2.0.0-rc.1",
      files: [
        { url: assetName("2.0.0-rc.1"), sha512: "deadbeef" },
        { url: "mcp-servers-for-revit-2.0.0-rc.1-Revit2021.zip", sha512: "ziphash" },
        { url: "install.ps1", sha512: "script-hash" },
      ],
    };
    expect(parseLatestYml(renderLatestYml(manifest))).toEqual(manifest);
  });

  it("preserves server, add-ins, and installer ordering", () => {
    const manifest = { version: "1.4.0", files: [
      { url: assetName("1.4.0"), sha512: "exe" },
      { url: "mcp-servers-for-revit-1.4.0-Revit2021.zip", sha512: "addin" },
      { url: "install.ps1", sha512: "installer" },
    ] };
    expect(parseLatestYml(renderLatestYml(manifest)).files.map((file) => file.url)).toEqual(manifest.files.map((file) => file.url));
  });

  it("computes base64 sha512 digests", () => {
    expect(sha512Base64(Buffer.from("hello"))).toBe(
      "m3HSJL1i83hdltRq0+o9czGb+8KJDKra4t/3JRlnPKcjI8PZm6XBHXx6zG4UuMXaDEZjR1wuXDre9G9zvN7AQw==",
    );
  });
});

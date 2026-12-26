# Security Policy

## Architecture & Threat Model

PriceMemoDesktop is a local-first Windows desktop application built on .NET Framework 4.x WinForms and Microsoft Edge WebView2:

- **Isolated Local Origin**: The UI (`ui/live-rss.html`) is served through a virtual host (`https://radar.localhost`) mapped strictly to `ui/` with `CoreWebView2HostResourceAccessKind.Deny`.
- **Safe External Navigation**: All outbound links are validated with `IsSafeHttpsUri` (backend) and `safeHref` (frontend), allowing only `https://` destinations and blocking loopback/local hosts.
- **Hardened XML & JSON Parsing**:
  - Every `XmlReader` uses `DtdProcessing.Prohibit` and `XmlResolver = null` to eliminate XXE and DTD expansion risks.
  - Every `new Regex(...)` specifies an explicit `500ms` match timeout to prevent ReDoS backtracking.
  - JSON serialization creates a fresh `JavaScriptSerializer` per call via `Codec()` to avoid shared mutable state across threads.
- **Local-Only Persistence**: User preferences, watchlists, alert rules, and caches remain on the local disk (`cache/` and WebView2 profile). Writes use atomic temporary-file replacement in UTF-8 without BOM.

## Supported Versions

| Version | Supported |
| --- | --- |
| `v24.5.x` | Yes |
| `< v24.5` | No (upgrade to latest release) |

## Reporting a Vulnerability

If you discover a security issue (such as unsafe URL handling, XML/JSON parsing defects, XSS in `ui/live-rss.html`, or script injection in build scripts):

1. Open a private GitHub Security Advisory on the repository (or if unavailable, open a minimal issue without posting exploit payloads against third-party services).
2. Include the affected file path, line numbers, reproduction steps, and expected vs actual behavior.
3. Maintainers aim to acknowledge valid reports within 7 days and ship a patched release promptly.

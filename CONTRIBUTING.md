# Contributing to PriceMemoDesktop

Thank you for contributing to PriceMemoDesktop. Please follow these repository conventions so zero-SDK builds and security checks remain green.

## Development Setup

- OS: Windows 10/11 x64
- Compiler: Built-in `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` (no Visual Studio or .NET SDK required)
- Optional: Node.js (for `vm.Script` syntax verification of `ui/live-rss.html`)

Run the full verification gate before opening a pull request:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\verify.ps1
```

## Mandatory Engineering Standards

1. **Strict C# 5 Syntax**: All `src/*.cs` files must compile cleanly under `/langversion:5` / .NET Framework 4.x `csc.exe` with `/warn:4 /warnaserror+`. Do not use `?.`, `$""`, `nameof`, expression-bodied members (`=>`), `out var`, or `ValueTuple`.
2. **Regex Timeout**: Every `new Regex(...)` constructor must specify an explicit `TimeSpan` match timeout (standard: `TimeSpan.FromMilliseconds(500)`).
3. **Thread-Safe JSON**: Always allocate a fresh `JavaScriptSerializer` per call via `Codec()`. Do not store shared mutable serializer instances in static or instance fields.
4. **Hardened XML & URLs**:
   - Use `XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }` for RSS/Atom feeds.
   - Validate all external URLs with `IsSafeHttpsUri` (backend) and `safeHref` (frontend).
5. **UTF-8 Without BOM & Frontend Discipline**:
   - Keep `ui/live-rss.html`, JSON caches, YAML, and Markdown files encoded as UTF-8 without BOM.
   - Escape all dynamic HTML content with `e(...)`. Avoid inline event handlers and `MutationObserver`.
   - Maintain raw-string-reference memoization for every `get*Data()` helper (`fn() === fn()`).
6. **Zero Secrets / Runtime State**: Never commit `cache/`, `dist/`, `backups/`, `*.WebView2/`, user watchlists, or local file paths containing personal usernames.

## Pull Request Flow

1. Fork and branch from `main`.
2. Keep changes scoped to the feature or fix and avoid unrelated refactoring.
3. Run `.\scripts\verify.ps1` and note the result in the PR checklist.
4. Open a PR using `.github/PULL_REQUEST_TEMPLATE.md`.

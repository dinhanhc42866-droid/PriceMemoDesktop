## Summary

<!-- Describe what this PR changes and why. -->

## Checklist

- [ ] Strict C# 5 compatibility preserved (no `?.`, `$""`, `nameof`, `=>` members, `out var`, `ValueTuple`).
- [ ] Every `new Regex(...)` specifies an explicit `TimeSpan` match timeout.
- [ ] No shared mutable `JavaScriptSerializer` fields (use fresh `Codec()`).
- [ ] All external URLs validated via `IsSafeHttpsUri` / `safeHref`.
- [ ] `ui/live-rss.html` remains UTF-8 without BOM with `e(...)` escaping.
- [ ] `.\scripts\verify.ps1` passed locally with 0 warnings/errors.

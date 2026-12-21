# Contributing to Folio

Thanks for your interest in improving Folio. Bug reports, feature suggestions,
documentation fixes, and pull requests are all welcome.

## Reporting bugs and suggesting features

- Search the existing [issues](https://github.com/yahiashawon/folio/issues) first.
- Use the issue templates so reports include the Folio version, Windows version,
  and clear reproduction steps.
- For bugs, a small PDF that reproduces the problem helps a lot. Remove any
  private or sensitive content before sharing a document.
- Please report security problems privately — see [SECURITY.md](SECURITY.md).

## Development setup

Requirements:

- Windows 10 (1809 or newer) or Windows 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Inno Setup 7](https://jrsoftware.org/isinfo.php) (or 6) — only needed to build the installer

```powershell
# Build and run the app from source
dotnet build src\PdfReader.App
dotnet run --project src\PdfReader.App

# Run the test suite
dotnet test tests\PdfReader.Tests

# Full release pipeline: tests → single-file publish → installer
powershell -ExecutionPolicy Bypass -File tools\build.ps1
```

The published app is written to `artifacts\publish\Folio.exe` and the installer
to `dist\Folio-Setup-<version>.exe`. Both directories are ignored by Git.

## Pull requests

1. Open an issue first for larger changes so the approach can be discussed.
2. Create a topic branch from `main`.
3. Keep each pull request focused on one change.
4. Add or update xUnit tests for engine and document-behaviour changes.
5. Make sure `tools\build.ps1` completes without warnings or test failures.
6. Update `README.md` and `CHANGELOG.md` when behaviour or features change.

## Code style

- Match the style of the surrounding code; keep the existing project structure.
- Nullable reference types are enabled — avoid introducing new warnings.
- Core logic (`src/PdfReader.Core`) must stay free of WPF dependencies so it
  remains testable.
- Keep third-party dependencies minimal and license-compatible with MIT.

## License

By contributing to Folio, you agree that your contributions will be licensed
under the [MIT License](LICENSE).

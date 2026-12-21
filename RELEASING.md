# Releasing Folio

Folio uses [Semantic Versioning](https://semver.org/) and a tag-driven release
workflow. The version in `Directory.Build.props` is the single source of truth:
`tools\build.ps1` reads it and passes it to the installer, and the release
workflow checks that the Git tag matches it.

## 1. Prepare the release

1. Update `<Version>` in `Directory.Build.props` (for example `1.0.0` → `1.0.1`).
2. Move the `Unreleased` entries in `CHANGELOG.md` under the new version with
   today's date, and add the new comparison link at the bottom.
3. If needed, update screenshots in `docs/screenshots/` and the README.
4. Run the full pipeline locally and install the result once:

   ```powershell
   powershell -ExecutionPolicy Bypass -File tools\build.ps1
   ```

5. Commit the release prep and merge it to `main`:

   ```powershell
   git add -A
   git commit -m "Release v1.0.1"
   git push origin main
   ```

## 2. Tag and publish

```powershell
git tag -a v1.0.1 -m "Folio 1.0.1"
git push origin v1.0.1
```

Pushing a `v*` tag runs `.github/workflows/release.yml`, which:

- runs the test suite,
- publishes the single-file `Folio.exe`,
- compiles `Folio-Setup-<version>.exe` with Inno Setup,
- writes `SHA256SUMS.txt`,
- creates a GitHub Release with generated notes and attaches the installer,
  the standalone `Folio.exe`, and the checksums.

The tag must be `v<Version>` (for example `v1.0.0` for `1.0.0`), otherwise the
workflow stops before publishing.

Check the release page and the workflow run, then download the installer once
to confirm it launches and uninstalls cleanly.

### Manual fallback

If Actions is unavailable, run `tools\build.ps1` locally and create the release
with the GitHub CLI:

```powershell
gh release create v1.0.1 dist\Folio-Setup-1.0.1.exe artifacts\publish\Folio.exe `
  --title "Folio 1.0.1" --generate-notes
```

(Include a `SHA256SUMS.txt` if you generate one.)

## 3. Working in a private repository first

The repository can live as a **private** repo before it is opened up:

1. Create the empty private repository `yahiashawon/folio` on GitHub (do not
   initialize it with a README, license, or `.gitignore`).
2. Push `main` and tags as usual. CI, releases, and collaborator downloads work
   normally in private repositories.
3. Before changing visibility to public, check:
   - CI is green on `main`.
   - No secrets, private documents, or personal paths are in the working tree or
     in the Git history (`git log --stat`, `git grep` for tokens and keys).
   - The README, screenshots, and issue templates look right when viewed
     logged out or in an incognito window after the switch.
   - The latest release contains the installer, `Folio.exe`, and
     `SHA256SUMS.txt`.
4. Go to **Settings → General → Danger Zone → Change repository visibility →
   Make public**.
5. After making it public:
   - Enable private vulnerability reporting under **Settings → Security**.
   - Verify the Actions badges render and the release assets download without
     signing in.
   - Optionally add repository topics such as `pdf`, `pdf-reader`, `wpf`,
     `dotnet`, `windows`, `pdfium`, and `open-source`.

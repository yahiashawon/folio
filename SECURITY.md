# Security Policy

## Supported versions

| Version | Supported |
| --- | --- |
| 2.2.x | Yes |
| < 2.2 | No |

## Reporting a vulnerability

Please **do not** open a public issue for security problems.

- Preferred: use GitHub's private vulnerability reporting on the
  [Security tab](https://github.com/yahiashawon/folio/security/advisories/new).
- Alternatively, email **yhshawon10@gmail.com** (or **yahiashawon@ihep.com**)
  with a short description, the Folio version, reproduction steps, and any
  proof-of-concept file.

You can expect an acknowledgement within a few days. Please give time for a fix
to be prepared and released before disclosing the issue publicly.

## Scope

In scope:

- The Folio desktop application and installer
- Save, annotation, form-filling, and page-operation handling that could corrupt
  documents or expose data
- Build and release scripts in this repository

Out of scope:

- Vulnerabilities in the bundled PDFium engine itself — please report those to
  the [PDFium project](https://pdfium.googlesource.com/pdfium/) or Chrome's
  vulnerability programme.
- Issues that require a malicious PDF to exploit a third-party library and are
  not specific to Folio.

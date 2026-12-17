# Security Policy

## Supported Versions

Security fixes are made on the `develop` branch and ship with the next release. Earlier releases do not receive fixes.

| Version | Supported |
| --- | --- |
| Latest [release](https://github.com/pyrevitlabs/pyRevit/releases) | Yes |
| WIP builds from `develop` | Yes |
| Earlier releases | No, upgrade to the latest release |

[CI/CD and release flow](docs/ci-cd.md) describes how `develop` and `master` turn into WIP builds and releases.

## Reporting a Vulnerability

**Please do not report security vulnerabilities through public pyRevit GitHub issues, discussions, or pull requests.**

Instead, report it privately with the **Report a vulnerability** button on the [Security tab](https://github.com/pyrevitlabs/pyRevit/security) of the repository. If you can not use GitHub, send an email to hello@pyrevitlabs.io.

Please include as much of the information listed below as you can to help us better understand and resolve the issue:

- The type of issue (e.g., buffer overflow, SQL injection, or cross-site scripting)
- Full paths of source file(s) related to the manifestation of the issue
- The location of the affected source code (tag/branch/commit or direct URL)
- Any special configuration required to reproduce the issue
- Step-by-step instructions to reproduce the issue
- Proof-of-concept or exploit code (if possible)
- Impact of the issue, including how an attacker might exploit the issue

This information will help us triage your report more quickly.

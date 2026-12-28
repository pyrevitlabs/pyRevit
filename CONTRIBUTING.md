# Contributing to pyRevit

Thank you for helping. There are several ways to contribute.

## Report a bug or ask for a feature

Open an issue on [GitHub](https://github.com/pyrevitlabs/pyRevit/issues/new/choose) and follow the template. [Reporting issues](docs/help/reporting-issues.md) explains how to collect the information that helps most.

For questions and ideas, use the [pyRevit forum](https://discourse.pyrevitlabs.io).

## Improve the documentation

The documentation lives in the `docs/` folder. See [Documentation and tutorials](docs/contribute/documentation.md).

## Translate pyRevit

See [Translate pyRevit](docs/contribute/translate.md).

## Change the code

1. Fork the repository and create a branch from `develop`.
1. Set up your environment with the [Developer's guide](docs/dev-guide.md).
1. Follow the [code style](docs/pyrevit-style.md) and the [testing policy](docs/testing.md).
1. Open a pull request against `develop`.

[Repository organization](docs/repo-organization.md) and [Understanding pyRevit Architecture](docs/architecture.md) describe where things are.

Maintainers: see [CI/CD and release flow](docs/ci-cd.md) for the tag-driven release process.

### Naming (recommended)

These are recommendations, not merge requirements, and no CI check enforces them.

- **Branch:** `<type>/<issue>-<short-slug>`, e.g. `fix/4612-env-dotnet-labels`. Leave out the number if there is no issue. For documentation, use `doc/`: Git rejects `docs/...` where a `docs` branch exists, as in the pyRevit repository.
- **Commit and PR title:** `<type>(<scope>): <summary>`, e.g. `fix(family): keep the good solids in Convert ACIS`.
- **Types:** `feat`, `fix`, `docs`, `refactor`, `style`, `test`, `perf`, `build`, `ci`, `chore`.
- **Scope:** the affected area, e.g. `agent`, `cli`, `loader`, `forms`. Optional.
- **Closing issues:** `Resolves #<issue>` in the pull request template closes the issue on merge into `develop`. Use `Refs #<issue>` if the issue should stay open.
- **Labels:** maintainers set them; contributors don't need to.

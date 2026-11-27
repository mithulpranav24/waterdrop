# Contributing to WaterDrop

Thank you for your interest in contributing to **WaterDrop**! Whether you are fixing a bug, improving the UI, adding tests, or refining documentation, your help is appreciated.

## Code of Conduct

Please read and follow our [Code of Conduct](CODE_OF_CONDUCT.md) in all project spaces.

## Development Prerequisites

* Windows 10 (1809+) or Windows 11 (`x64`)
* [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (matching `global.json`)
* [Inno Setup 6](https://jrsoftware.org/isinfo.php) *(only required if modifying or testing `installer/`)*
* Git

## Repository Layout

* `src/WaterDrop.Core/` — Platform-agnostic .NET networking, discovery, transfer protocol, adapter ranking, and trust store (zero UI dependencies).
* `src/WaterDrop.App/` — WinUI 3 desktop application (Views, ViewModels, Windows services).
* `tests/WaterDrop.Core.Tests/` — xUnit unit and loopback integration tests.
* `installer/` — Inno Setup packaging script and assets.
* `docs/` — Architecture and protocol specifications.

## Getting Started

1. **Fork** the repository and clone your fork:
   ```powershell
   git clone https://github.com/<your-username>/waterdrop.git
   cd waterdrop
   ```
2. **Create a feature branch** from `main`:
   ```powershell
   git checkout -b feat/short-description
   ```
3. **Build, format, and test** locally:
   ```powershell
   dotnet restore WaterDrop.sln
   dotnet build WaterDrop.sln --configuration Release
   dotnet test WaterDrop.sln --configuration Release
   dotnet format WaterDrop.sln --verify-no-changes
   ```

## Coding Standards

* Follow the rules enforced in `.editorconfig` and `Directory.Build.props` (file-scoped namespaces, nullable reference types enabled, latest C# analyzers).
* Keep networking and transfer logic inside `WaterDrop.Core` without taking UI dependencies.
* Add unit or loopback tests in `tests/WaterDrop.Core.Tests` for protocol, framing, path-sanitization, or adapter-selection changes.
* Keep pull requests focused and reasonably sized.

## Commit & Pull Request Guidelines

WaterDrop follows the [Conventional Commits v1.0.0](https://www.conventionalcommits.org/) specification. Both commit messages and Pull Request titles must follow this format:

```text
<type>(<scope>): <short imperative summary>
```

* **Allowed types:** `feat`, `fix`, `docs`, `style`, `refactor`, `perf`, `test`, `build`, `ci`, `chore`, `revert`
* **Common scopes:** `repo`, `core`, `network`, `discovery`, `transfer`, `trust`, `app`, `ui`, `installer`, `ci`, `docs`
* **Summary rules:** Use lowercase imperative mood (`add`, `fix`, `update` — not `added` or `fixes`), keep the entire header line `<= 72` characters, and do not end with a period.
* **Examples:**
  * `feat(network): prioritize Ethernet links over Wi-Fi`
  * `fix(transfer): clean up partial files on cancellation`
  * `docs(repo): document discovery beacon payload`

### Pull Request Checklist

* Use a Conventional Commit format for your PR title (enforced automatically by GitHub Actions).
* Fill out the [Pull Request Template](.github/PULL_REQUEST_TEMPLATE.md) when submitting your PR.
* Ensure all GitHub Actions CI checks pass before requesting review.

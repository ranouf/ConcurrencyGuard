# Contributing to ConcurrencyGuard

Use [GitHub issues](https://github.com/ranouf/ConcurrencyGuard/issues) for bugs and proposals. Follow [SECURITY.md](SECURITY.md) for sensitive reports.

Install the .NET 10 SDK and .NET 8 and 10 ASP.NET Core runtimes. Run `dotnet restore ConcurrencyGuard.slnx`, `dotnet build ConcurrencyGuard.slnx -c Release --no-restore`, and `dotnet test tests/ConcurrencyGuard.Tests/ConcurrencyGuard.Tests.csproj -c Release --no-restore` before opening a pull request. Set `CONCURRENCYGUARD_SQLSERVER` to run the SQL Server integration test locally. The CI workflow runs it automatically.

Document changes to public APIs and add tests for concurrency semantics. Do not publish packages from a feature branch or a push to `main`; the release workflow requires a validated version tag and manual dispatch.

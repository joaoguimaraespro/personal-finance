---
description: .NET testing: xUnit, assertion and mocking libraries, Testcontainers, WebApplicationFactory, architecture tests
paths:
  - "**/*.cs"
  - "**/*Tests.csproj"
---
# C# testing

Extends [common/testing.md](../common/testing.md).

## Tools
- xUnit (v3 or the repo's version) for unit and integration tests; the repo's runner (`dotnet test`, Microsoft
  Testing Platform where configured).
- Assertions: the library the repo already uses (AwesomeAssertions, the maintained fork of FluentAssertions, or
  Shouldly). Do not add FluentAssertions 8+ (commercial licence).
- Mocks: NSubstitute or Moq, only at boundaries; prefer real domain objects and in-memory fakes of interfaces.
- Testcontainers (PostgreSQL etc.) for integration tests that need real infrastructure; never the EF in-memory
  provider for behaviour that depends on the database.

## Layout
- One test project per module or layer (`<Module>.Tests`), mirroring `src/`; integration tests in their own project
  (`<Module>.IntegrationTests`, namespace ending `.IntegrationTests`) so the fast gate can filter them out when they
  need Docker. The merge gate runs those projects one at a time (`project-structure.md`, Gate).
- Test names describe behaviour: `Create_ReturnsConflict_WhenNameExists`. Arrange, Act, Assert.

## What to cover
- Domain: factories and state transitions, including every `Error` path.
- Handlers: success and each failure `Result`.
- API: `WebApplicationFactory<TEntryPoint>` through HTTP, so auth, validation, serialization and Problem Details
  are exercised; include a request without a token and one for the wrong tenant.
- Architecture tests for module boundaries and layering where the repo has them.

<!-- Adapted from affaan-m/ECC rules/csharp/testing.md (MIT) at d2ef268 (upstream AwesomeAssertions won over the Ordo frozen copy's FluentAssertions); merged with ordo-api AGENTS.md (test-first per module *.Tests) and personal-finance-sdd (Integration.Tests need Docker, architecture tests). -->

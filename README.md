# Stack Or Borrow

A multiplayer card board game where players take turns creating rank-matched stacks or borrowing cards from other players' unlocked stacks.

## Repository Structure

```text
stackOrBorrow/
├── docs/
│   └── stellar-mantis-implementation-plan.md
│
├── shared/
│   ├── StackOrBorrow.Core/              # Pure .NET 10 game engine (rules, state, validation, practice bot)
│   ├── StackOrBorrow.Core.Tests/        # xUnit tests for game rules & edge cases
│   └── StackOrBorrow.Contracts/         # Shared DTOs & strongly typed SignalR hub interfaces
│
├── server/
│   ├── StackOrBorrow.Server.sln
│   ├── StackOrBorrow.Server.Api/        # ASP.NET Core .NET 10: Room Manager, REST API, SignalR Hubs, EF Core
│   ├── StackOrBorrow.Server.Admin/      # Blazor Web App (.NET 10): Web-based Admin Interface
│   └── StackOrBorrow.Server.Tests/      # xUnit tests for room lifecycle & concurrency locking
│
└── client/
    ├── StackOrBorrow.Client.sln
    ├── StackOrBorrow.Client.App/        # Blazor + ElectronNET.Core.AspNet (.NET 10) desktop app
    └── StackOrBorrow.Client.Tests/      # bUnit UI & client move-preview tests
```

## Prerequisites

- **.NET 10 SDK**
- **Node.js 22+** (required for Electron.NET desktop packaging)

## Quick Start

### Server Manager Solution
```bash
dotnet build server/StackOrBorrow.Server.sln
dotnet test server/StackOrBorrow.Server.sln
dotnet run --project server/StackOrBorrow.Server.Api
dotnet run --project server/StackOrBorrow.Server.Admin
```

### Game Client Solution (Electron + Blazor)
```bash
dotnet build client/StackOrBorrow.Client.sln
dotnet test client/StackOrBorrow.Client.sln
dotnet run --project client/StackOrBorrow.Client.App
```

# DependencyInjection

Central service registration for the API host.

**Owns:** `ServiceCollectionExtensions.AddDocAI` wiring modules to interfaces.

**Must not:** Business logic or HTTP routes.

**Entry points:** `Program.cs` → `AddDocAI(configuration)`.
# Conventions

Coding style and structural conventions for Ghost.Proxy.

> These complement the summary in the root `AGENTS.md`. When in doubt, match the
> surrounding code and keep diffs consistent with it.

## Language & project settings

- C# with **nullable reference types** enabled.
- `ImplicitUsings` enabled unless a project has a reason to disable it.
- Target `.NET 10`.
- Treat warnings as errors where practical; don't suppress them without justification.

## Naming

| Element | Convention | Example |
|---------|------------|---------|
| Types, members, public | `PascalCase` | `ProxyServer`, `HandleRequest` |
| Private fields | `_camelCase` | `_logger`, `_options` |
| Locals & parameters | `camelCase` | `requestStream`, `count` |
| Interfaces | `I` prefix + `PascalCase` | `IProxyHandler` |
| Type parameters | `T` prefix | `TRequest`, `TResult` |
| Async methods | `Async` suffix | `SendAsync`, `ReadBodyAsync` |

## Style

- Prefer expression-bodied members and modern C# where it improves clarity.
- Use `var` when the type is obvious; be explicit otherwise.
- Keep methods small and single-purpose.
- Avoid comments that restate the code; comment the *why*, not the *what*.
- Format with `dotnet format` before committing.

## Dependency injection

- Register dependencies explicitly; use constructor injection.
- Avoid the service-locator pattern and static mutable state.
- Group related services behind an interface where it aids testability.

## Error handling

- Fail fast with clear exceptions; don't swallow exceptions silently.
- For I/O-bound work, use `async/await` end-to-end; never `.Result`/`.Wait()`.
- Log at appropriate levels; never log secrets or sensitive payload data.

## Testing

- Framework: xUnit (unless a project states otherwise).
- Test naming: `Method_Scenario_ExpectedResult`.
- Keep tests independent and deterministic; no reliance on external network state.
- Aim for meaningful coverage of proxy behavior (parsing, forwarding, edge cases).

## Git & commits

- Small, focused commits with imperative-mood messages.
- Reference the change's *why* in the message body when non-obvious.
- Do not commit generated artifacts (`bin/`, `obj/`) or ignored files.

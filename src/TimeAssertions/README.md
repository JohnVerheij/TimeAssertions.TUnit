# TimeAssertions

[![NuGet](https://img.shields.io/nuget/v/TimeAssertions.svg)](https://www.nuget.org/packages/TimeAssertions/)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)
[![.NET](https://img.shields.io/badge/.NET-10.0%20%7C%2011.0-512BD4.svg)](https://dotnet.microsoft.com/download/dotnet)

> **Scope:** Test projects only. Not intended for production code.

> Part of the **[DotNetAssertions](https://dotnetassertions.dev)** family. This is the framework-agnostic core; the TUnit assertions live in the matching `.TUnit` package.

Framework-agnostic test infrastructure for the TimeAssertions package family: timer observation, an observed fake clock that advances without real time, and rendering helpers. The assertion APIs ship in the framework-specific adapter package, `TimeAssertions.TUnit`.

> **Most users want [`TimeAssertions.TUnit`](https://www.nuget.org/packages/TimeAssertions.TUnit/), not this package directly.** This package ships the framework-agnostic building blocks; the adapter package adds the assertion entry points your test framework expects.

---

## What's in this package

- **`TimeRenderingHelpers`**: formatting utilities for elapsed durations and time budgets in failure-message context. Pure, allocation-conscious.
- **`ObservableTimeProvider`**: a `TimeProvider` decorator that tracks the timers created against it (`ActiveTimerCount`, `ActiveTimers`, `NextTimerDueTime`) and counts their creations, disposals, and callback fires (`TimersCreatedCount`, `TimersDisposedCount`, `TimerFireCount`; cumulative, never decremented) so adapter packages can assert on timer-disposal, leak, schedule, and fire-count behavior without advancing the clock. Its waits (`WaitUntilAsync`, `WaitForTimersCreatedAsync`, `WaitForTimersDisposedAsync`) re-check their condition on each timer change, with no polling and no real-time delay; a canceled count wait says how many timers it saw. `StartAndWaitForTimersCreatedAsync` starts an operation and waits until it has created its timers, counted from the start, and fails at once when the operation completes or fails first. Reflection-free, AOT-compatible, thread-safe.
- **`ObservableFakeTimeProvider`**: an `ObservableTimeProvider` over its own `FakeTimeProvider`, one object to inject, advance, and observe. `AdvanceAndSettleAsync` advances and waits until the woken loops have armed their next wait (a timer created with a due time, or re-armed with Change), also several times in a row; `AdvanceWhenTimersCreatedAsync` and `AdvanceAndSettleWhenTimersCreatedAsync` first wait until the loops have created their timers; `AdvanceOnEachTimerUntilAsync` and `AdvanceUntilAsync` drive a loop through any number of timed waits without real time. `AdvanceOnEachTimerUntilAsync` completes as the task it advances for did, rethrowing a fault, and its `Task<T>` form returns the task's result. When the token ends one of these waits, the cancellation says how far the clock moved.
- **`ActiveTimerInfo`**: a readonly record struct describing a tracked timer's schedule (`DueTime`, `Period`) and its fire count (`TimesFired`), returned by `ObservableTimeProvider.ActiveTimers`. `ObservableTimeProvider.MeasureActiveTimers()` returns it with the time left until the timer fires (`RemainingTime`), on an `ObservableFakeTimeProvider`.
- **`TimelineRenderer`** / **`TimelineEvent`**: render a sequence of timestamped events as deterministic, snapshot-friendly text.
- **Analyzers** for test code, which reach a project that references only `TimeAssertions.TUnit` too: `TIMEA001` (info) a real-time wait, `TIMEA002` (warning) a real-time wait in a method that moves a fake clock, `TIMEA003` (info) a wall-clock read, `TIMEA004` (warning) a fake clock moved inside a poll, `TIMEA005` (info) a `Stopwatch` duration passed to `Assert.That`, `TIMEA006` (info, off by default) `TimeProvider.System` in a unit test project. [Details and configuration.](https://timeassertions.dev/#analyzers)

## Test-framework adapters

| Package | Test framework | Status |
|---|---|---|
| [`TimeAssertions.TUnit`](https://www.nuget.org/packages/TimeAssertions.TUnit/) | TUnit | Available now |

Adapters for other test frameworks (NUnit, xUnit, MSTest) are not planned; the family targets TUnit.

## Installation

```bash
dotnet add package TimeAssertions.TUnit
```

`TimeAssertions` comes transitively. You don't need to install it directly unless you want `ObservableFakeTimeProvider` without TUnit. It depends on `Microsoft.Extensions.TimeProvider.Testing` (MIT, from Microsoft) for `FakeTimeProvider`, and has no TUnit dependency; `TimeAssertions.TUnit` needs TUnit 1.95.10 or later.

## Stability

This is a 0.x package: a minor version may contain breaking changes, and the [CHANGELOG](https://github.com/JohnVerheij/TimeAssertions.TUnit/blob/main/CHANGELOG.md) lists every one. The exact text format of `TimeRenderingHelpers` output is **not stable** and may gain extra detail or change formatting in any release.

## License

[MIT](https://github.com/JohnVerheij/TimeAssertions.TUnit/blob/main/LICENSE). Copyright (c) 2026 John Verheij.

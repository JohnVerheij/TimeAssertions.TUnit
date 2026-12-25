# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

> *History note:* All version sections were reformatted on 2026-07-05 for one-time
> [CONVENTIONS &sect;CHANGELOG](CONVENTIONS.md) conformance: forbidden sub-headers folded into
> the six Keep a Changelog headers, non-user-facing content removed (internal refactors, test
> counts, coverage numbers, CI and build hygiene, governance churn, roadmap notes), bullets
> kept in past-tense active voice with code-formatted API leads. The nuget.org Release Notes
> tab and the GitHub Release for each shipped version are unchanged. A CI `family-lint` gate
> keeps future sections conforming; each is frozen per Rule 7 once shipped.

## [Unreleased]

## [0.14.0] - 2026-12-25: the time left on a timer

### Added

- **`HasTimerDueIn(TimeSpan remaining, int atLeast = 1)`**: at least `atLeast` active timers have exactly `remaining` left before they fire, such as 7 seconds after an advance of 3 seconds on a timer set to 10. It is for a deadline that keeps running while the fake clock moves, such as a time budget that several calls share. `HasTimerScheduled` finds a timer by the due time it was set with, which an advance does not shorten.
- **`ObservableTimeProvider.MeasureActiveTimers()`** lists the active timers as `ActiveTimers` does, with the time left on each in the new **`ActiveTimerInfo.RemainingTime`**. The time left is known on an `ObservableFakeTimeProvider` that is advanced with its own members, and is `null` on another provider. `ActiveTimers` does not read the clock and leaves `RemainingTime` `null`.
- **`TimeRenderingHelpers.FormatDurationExact(TimeSpan duration)`** formats a duration as `FormatDuration` does, but with every digit it has: `4.321s` where `FormatDuration` gives `4.3s`.

### Changed

- **`TUnit.Assertions`** and **`TUnit.Core`** minimum versions raised from 1.90.6 to 1.95.10.
- **Failure texts that list the active timers**, and the expectation of `HasTimerScheduledEventually`, give each time in full instead of rounded, since the assertions compare them exactly: `4.321s` instead of `4.3s`.
- **`ActiveTimerInfo.ToString()`** ends with the new `RemainingTime`.
- **`HasNextTimerDueApproximately`** and **`HasPendingTimerDueWithin`** say `its due time was 600ms` instead of `it was due in 600ms`. They compare the due time the timer was set with, and less may be left of it. Their documentation, and that of `NextTimerDueTime`, now says so.
- **The README** says when an analyzer rule that is information by default becomes a warning (a blanket severity in `.editorconfig`, not `AnalysisMode=All`), and shows how to give a block of several statements a time budget and how to wait for state that no timer change signals.

### Fixed

- **The assertions that TUnit generates from a method** (all but the `…Eventually` and `WithinTimeBudget…` ones) lost the exception of a source that threw, such as a delegate that computes the value. The failure named only its type. It is now the inner exception of the failure, so the test output shows its message and stack trace.
- **A timer that one thread changed or disabled just as another thread advanced an `ObservableFakeTimeProvider` to its due time** could be listed as fired (with its period as the due time, or as disabled), although it carried the new schedule. `AdvanceAndSettleAsync` and the other settle helpers could then wait for a next timer until their token was canceled. The lists, the assertions on them and the settle helpers now follow the change. One case is left: a new due time that is no longer than the advance, where nothing tells which of the two schedules fired.
- **A timer that was disabled with a due time such as -1.5 ms** was listed as pending. .NET drops the part below a millisecond, so it counts as `Timeout.InfiniteTimeSpan`, and the lists and assertions now show the timer as disabled.

## [0.13.0] - 2026-12-09: advance when timers exist, repeated settles, the first analyzers

### Added

- **`ObservableFakeTimeProvider.AdvanceWhenTimersCreatedAsync(long count, TimeSpan delta, CancellationToken cancellationToken)`** waits until `count` timers have been created through the provider, then advances the fake clock by `delta`: the wait for the loops' first timers and the advance in one call. When the timers already exist, the clock moves before the call returns. When the token ends the wait, the `OperationCanceledException` says how many timers it waited for, how many were created, and that the clock did not move.
- **`ObservableFakeTimeProvider.AdvanceAndSettleWhenTimersCreatedAsync(long count, TimeSpan delta, CancellationToken cancellationToken)`** does the same and then settles as `AdvanceAndSettleAsync` does, until the loops woken by the advance have armed their next timers.
- **`ObservableFakeTimeProvider.AdvanceAndSettleAsync(TimeSpan delta, int times, CancellationToken cancellationToken)`** advances and settles `times` times in a row. When a step's woken loop arms nothing, the cancellation says how many advances were made.
- **`ObservableTimeProvider.StartAndWaitForTimersCreatedAsync(Func<Task> start, long count, CancellationToken cancellationToken)`** starts an operation, waits until `count` timers have been created since it started, and returns the operation's task without waiting for it to complete: a test no longer reads the count of earlier timers and adds to it. The count is the provider's, so a timer that other code creates during the wait counts too: use it while the operation is the only code creating timers. When the operation completes before it created them, the call rethrows the operation's failure, or throws an `InvalidOperationException` that says how many timers were created.
- **`HasAtMostActiveTimerCount(int count)`** on `ObservableTimeProvider`: at most `count` timers are active, the synchronous form of `HasAtMostActiveTimerCountEventually`. A failure lists each active timer's schedule after `found 3 (maximum=2, actual=3)`.
- **Analyzers for test code**, shipped in the TimeAssertions package; a project that references only TimeAssertions.TUnit gets them too. Each diagnostic links to its README section.
- **`TIMEA001`** (info): `Thread.Sleep`, or `Task.Delay` without a `TimeProvider`, waits in real time. A delay given to `Task.WhenAny` together with a task that is not itself a `Task.Delay`, as an argument or in an array or collection expression, is a bound and is left alone; a spread (`..tasks`) does not count as such a task.
- **BREAKING:** **`TIMEA002`** (warning): such a wait, or a `Task.Delay` on `TimeProvider.System`, in a method that also moves a fake clock (`Advance`, `SetUtcNow`, `AdjustTime`, the advance helpers). A build with `TreatWarningsAsErrors` fails on such code until it is fixed or the rule is lowered in `.editorconfig` (`dotnet_diagnostic.TIMEA002.severity = suggestion`).
- **`TIMEA003`** (info): a read of `DateTime.Now`, `DateTime.UtcNow`, `DateTime.Today`, `DateTimeOffset.Now` or `DateTimeOffset.UtcNow`.
- **BREAKING:** **`TIMEA004`** (warning): a fake clock moved inside the poll of TUnit's `Eventually` or `WaitsFor`, of `SpinWait.SpinUntil`, `WaitUntilAsync` or `AdvanceUntilAsync`, directly or through methods of the same file, so the clock moves once per retry. A lambda or method group counts where it is called or given to a call or a constructor (also through `?:`, `??`, a delegate `+` and a local delegate the poll calls, with the values the local holds there in source order, not those assigned in another lambda or local function, and also when the callee only stores it), a local function where it is called; a delegate only stored, an `out` argument, or a lambda converted to an expression tree, does not count, and a poll inside a poll, also one in a same-file helper, is reported once. A build with `TreatWarningsAsErrors` fails on such code until it is fixed or the rule is lowered in `.editorconfig` (`dotnet_diagnostic.TIMEA004.severity = suggestion`).
- **`TIMEA005`** (info): a duration measured with a `Stopwatch` or with `TimeProvider.System.GetElapsedTime` given to `Assert.That`, also through a conversion, a `TimeSpan` member, an operator, either result of `?:` or operand of `??`, an assignment or a local (a deconstruction writes left to right, and an assignment in a lambda or local function that does not also hold the read does not count); a local given to an `out` or `ref` parameter, also as a `ref this` receiver, holds the callee's value afterwards. `WithinTimeBudget` gives an upper bound with a failure text.
- **`TIMEA006`** (info, off by default): `TimeProvider.System` in a project that enables the rule in its `.editorconfig` (a unit test project), the clock of a `Task.Delay` included (the message then advises waiting for the effect), except as the bound of the test's own `WaitAsync`, `CancellationTokenSource` or `Task.WhenAny`, and where `TIMEA002` reports the delay.

### Changed

- **`TUnit.Assertions`** and **`TUnit.Core`** minimum versions raised from 1.85.0 to 1.90.6.
- **`Microsoft.Extensions.TimeProvider.Testing`** minimum version raised from 10.11.0 to 10.11.1 on `net10.0`.
- **`Microsoft.Extensions.TimeProvider.Testing`** minimum version raised from 11.0.0 to 11.1.0 on `net11.0`.
- **The README section on MA0166** says that MA0166 also offers the fake clock for a `Task.Delay` in a test, which then waits for an advance that no one makes.

## [0.12.0] - 2026-11-15: .NET 11, timer assertion and timeline rendering fixes

### Added

- **.NET 11 target.** `TimeAssertions` and `TimeAssertions.TUnit` target `net10.0` and `net11.0`. The packed `.nuspec` of each has a dependency group per framework.

### Changed

- **`Microsoft.Extensions.TimeProvider.Testing`** 11.0.0 for `net11.0`; `net10.0` keeps 10.11.0.
- **`TUnit.Assertions`** and **`TUnit.Core`** minimum versions raised from 1.81.10 to 1.85.0: 1.83.0 is the first TUnit with a `net11.0` asset, and 1.85.0 keeps TUnit's OpenTelemetry and ASP.NET Core packages on OpenTelemetry 1.20.x for `net10.0`, so a project with one version for all its TUnit packages gets no .NET 11 packages there.
- **The TFM policy** in `CONVENTIONS.md` now reads: target every .NET version that is in Microsoft support, and drop one in the package's next release after its end-of-life date, instead of anchoring on the current LTS.
- **`AdvanceUntilAsync`** documents that its condition runs on the calling thread only for the first check; after a settle wait it can run on another thread.

### Fixed

- **`HasNextTimerDueApproximately`** and **`HasAdvancedApproximately`** no longer throw an `OverflowException` when the expected value is at an extreme of `TimeSpan` (for example `TimeSpan.MinValue`); the difference is compared exactly and the assertion fails with its usual message. `TimeRenderingHelpers.FormatDuration` renders `TimeSpan.MinValue` instead of throwing, and `FormatNextTimerDueMismatch` reports the largest duration for a difference beyond `TimeSpan.MaxValue`.
- **The fire-count failure texts** (`HasTimerFiredCount`, `HasNoTimerFired`, `HasTimerFiredAtLeast`) list timers with the same schedule by fire count, so the order no longer depends on the order the provider listed them in.
- **`TimelineRenderer.Render`** escapes a carriage return or line feed in an event label as `\r` or `\n`, so each event stays on one line as documented, and a backslash as `\\`, so a snapshot tells a real line break from a backslash followed by `n`. A baseline with a backslash in a label has to be accepted again.
- **`HasActiveTimers`** and **`HasNoTimerScheduled`** decide and describe from one snapshot of the active timers, so a timer created while the assertion runs cannot make the failure text contradict the verdict.

## [0.11.1] - 2026-11-09: a settle that waits for the loop's next wait, argument errors that name the argument

Patch release with no API change. A settle no longer ends on a deadline that a loop extends; the advance helpers reject a negative or overflowing advance by naming their own argument.

### Changed

- **`AdvanceUntilAsync`** documents that its condition must rest on what a periodic timer's ticks do, such as `TimerFireCount`, or the test waits for the loop's own signal after each `Advance`: a periodic timer gives no sign that its loop is waiting again, so a loop that awaits other work after its tick falls behind, and a `PeriodicTimer` that is not being awaited merges the ticks it missed.
- **`TUnit.Assertions`** and **`TUnit.Core`** minimum versions raised from 1.81.0 to 1.81.10.

### Fixed

- **`AdvanceAndSettleAsync`** and each step of **`AdvanceUntilAsync`** no longer count a `Change` that moves a timer that is still pending (for example a watchdog deadline extended with `CancelAfter`) as an arm. Such a change ended the settle before the woken loop had armed its next wait, so the next assertion raced the loop. A `Change` that re-arms a fired one-shot timer, or a timer that is disabled, still counts. The cancellation text says "re-armed with Change; moving a pending timer is not an arm".
- **`Advance`** and **`AdvanceAndSettleAsync`** throw an `ArgumentOutOfRangeException` that names `delta` for a negative `delta`, before the clock moves; `AdvanceAndSettleAsync` does so also when its token is already canceled. It named `delta.Ticks`, from inside the fake clock.
- **`Advance`**, **`AdvanceAndSettleAsync`**, **`AdvanceOnEachTimerUntilAsync`** and **`AdvanceUntilAsync`** throw an `ArgumentOutOfRangeException` that names `delta` or `step` for an advance that would move the clock past `DateTimeOffset.MaxValue`, before that advance moves the clock (the multi-step helpers keep the advances they made before it); it named `t`. With `AutoAdvanceAmount` set the check is left to the fake clock, because reading the clock then moves it.

**Upgrade:** raise `TUnit` (and a centrally pinned `TUnit.Assertions` or `TUnit.Core`) to 1.81.10 or later; a central pin below it fails the restore with NU1109 (package downgrade). A test whose loop extends a pending timer and then arms its next wait now sees that wait armed after the settle. A test that settled only because a pending timer was moved, with no next wait armed, now waits until its token is canceled, and the cancellation names the fired and armed counts.

## [0.11.0] - 2026-11-06: an advance that observes its task, cancellations that say why, one message rule

Minor release with breaking changes (see BREAKING and Upgrade). `AdvanceOnEachTimerUntilAsync` now fails when its task fails and returns its result; a wait that its token ends says what it saw, in an `OperationCanceledException`; every failure message states the expectation once and then only what was found. The `pollingInterval` overloads deprecated in 0.10.0 are removed.

### BREAKING

- **`ObservableFakeTimeProvider.AdvanceOnEachTimerUntilAsync(Task until, TimeSpan step, CancellationToken cancellationToken)`** now completes as `until` did: a fault of `until` is rethrown, and a cancellation of `until` rethrows its `OperationCanceledException`. Before, the call completed when `until` did and dropped its outcome, so a failed task could pass unnoticed. A test that awaits `until` after the call gets the same exception one line earlier. A test that expects the fault asserts on the call: `await Assert.That(() => clock.AdvanceOnEachTimerUntilAsync(run, step, ct)).Throws<X>();` (with `VSTHRD003` enabled, start the operation inside the lambda).
- **The five `[Obsolete]` `pollingInterval` overloads** of `HasNoActiveTimersEventually`, `HasActiveTimersEventually`, `HasActiveTimerCountEventually`, `HasAtLeastActiveTimerCountEventually` and `HasAtMostActiveTimerCountEventually` are removed, with the class `TimeAssertions.TUnit.EventuallyTimerAssertionExtensions` that held only them, as announced in 0.10.0.
- **`HasAdvancedExactly`, `HasAdvancedApproximately`, `HasUtcNow`, and `HasUtcNowApproximately`** return `AssertionResult` instead of `bool`, so a failure says how far the clock advanced, or where it stands, in a culture-independent format. Calls through `Assert.That(...)` compile unchanged; code that calls the methods directly as `bool` helpers must change, and code compiled against 0.10.0 must be rebuilt.
- **`WaitForTimersCreatedAsync`, `WaitForTimersDisposedAsync`, the six "eventually" timer assertions, and `AdvanceOnEachTimerUntilAsync`** throw, when their token ends the wait, an `OperationCanceledException` that says what was awaited and what was found (see Changed), instead of the `TaskCanceledException` that a cancellation during the wait threw before. Code that catches or asserts exactly `TaskCanceledException` there catches `OperationCanceledException`, the base type, which also covers the old one.

### Added

- **`ObservableFakeTimeProvider.AdvanceOnEachTimerUntilAsync<T>(Task<T> until, TimeSpan step, CancellationToken cancellationToken)`** advances as the `Task` form does and returns the result of `until`, for example the record of a task of LogAssertions' `WaitForLogAsync` on a `FakeLogCollector`.

### Changed

- **`WaitForTimersCreatedAsync`** and **`WaitForTimersDisposedAsync`** end, when their token is canceled, with an `OperationCanceledException` that names the count they waited for and the count they saw (`Waited for 3 timer(s) created, but 1 timer(s) were created before the wait was canceled.`), instead of a bare cancellation.
- **`AdvanceOnEachTimerUntilAsync`**, **`AdvanceAndSettleAsync`** and **`AdvanceUntilAsync`** say in their cancellation, and `AdvanceUntilAsync` also in its `TimeoutException`, how many times they advanced, by what step, how far in total, and the fake clock's time in the round-trip format; `AdvanceOnEachTimerUntilAsync` adds the timer counts, and the settle the fired and armed counts. A token that is already canceled before an advance stops them with the same description, before the clock moves (`AdvanceAndSettleAsync` and `AdvanceUntilAsync` threw a bare `The operation was canceled.` there).
- **The six "eventually" timer assertions** end, when their token (not their `timeout`) ends the wait, with an `OperationCanceledException` that names the expectation and what was found (`Canceled while waiting for no active timers: 1 remained (count=1):` and the timers), instead of `A task was canceled.`. The test is still recorded as canceled.
- **Failure messages** follow one rule. TUnit's `Expected …` line states the expectation (every timer and rate-limit assertion now sets one, instead of `to satisfy Method(args)`), and the `but …` text states only what was found, with its trailer and timer list. `HasUtcNow` and `HasUtcNowApproximately` name the expected time in the `but …` text instead, in the round-trip format, since TUnit would render it in the current culture in the `Expected …` line. A colon introduces the timer list only when one follows, a zero period renders as `one-shot`, the rate-limit timestamps align, and the call expression appears once (the "eventually" and budget assertions printed it twice). The `TimeRenderingHelpers` methods render the new texts.
- **`IsRecent`** throws `ArgumentOutOfRangeException` for a negative `window`, as its documentation said; a negative window always failed before.
- **`TUnit.Assertions`** and **`TUnit.Core`** minimum versions raised from 1.77.0 to 1.81.0.

**Upgrade:** remove the `pollingInterval` argument from the "eventually" timer assertions. After `AdvanceOnEachTimerUntilAsync`, remove an `await` of the same task: the call already rethrows its failure, and the `Task<T>` form returns its result. A test that expects the task to fail asserts on the call, as shown under BREAKING. Use `HasAdvancedExactly`, `HasAdvancedApproximately`, `HasUtcNow` and `HasUtcNowApproximately` through `Assert.That(...)`. Catch `OperationCanceledException` where code caught `TaskCanceledException` from a timer wait, an "eventually" assertion or `AdvanceOnEachTimerUntilAsync`. A test that pins a failure message text takes the new text.

## [0.10.0] - 2026-11-01: event-driven timer waits, an observable fake clock, due-time assertions

Minor release. The "eventually" timer assertions now react to each timer change instead of polling, the core gains awaitable timer events and an `ObservableFakeTimeProvider` that advances without real time, and new assertions find a timer by its due time. The `pollingInterval` overloads are deprecated (see Upgrade).

### Added

- **`ObservableFakeTimeProvider`** is an `ObservableTimeProvider` over its own `FakeTimeProvider`: one object to inject into the code under test, to advance (`Advance`, `SetUtcNow`), and to assert on. `Fake` exposes the owned `FakeTimeProvider` for its other settings.
- **`ObservableFakeTimeProvider.AdvanceAndSettleAsync(TimeSpan delta, CancellationToken cancellationToken)`** advances the fake clock and then waits until every loop woken by the advance has armed its next wait (as many timers created with a finite due time or re-scheduled with `Change` as one-shot timers fired), so the next assertion sees the loop's step completed without a real-time sleep. The counts are those of the whole provider, so it suits loops that are the only code arming timers on it. A loop that ends after its timer fired makes the wait run until the token is canceled; the `OperationCanceledException` then says how many timers fired and how many were armed.
- **`ObservableFakeTimeProvider.AdvanceOnEachTimerUntilAsync(Task until, TimeSpan step, CancellationToken cancellationToken)`** advances by `step` each time the code under test has created a timer, until `until` completes: it drives a reconnect backoff with any number of failed attempts. It counts every timer created on the provider, so it suits a provider the loop has to itself, and `step` must cover the loop's longest single wait.
- **`ObservableFakeTimeProvider.AdvanceUntilAsync(TimeSpan step, Func<bool> until, TimeSpan maxAdvance, CancellationToken cancellationToken)`** advances in settled steps until `until` holds, for loops driven by a periodic timer (for example "until `TimerFireCount` reaches 6"). It throws `TimeoutException` after `maxAdvance` of fake time (the last step is shortened so the clock never passes it), so the outcome is deterministic.
- **`ObservableTimeProvider.TimersCreatedCount`** and **`TimersDisposedCount`** count every timer created and disposed through the provider. Unlike `ActiveTimerCount`, they never go down, so "has the loop armed its second backoff" can be answered when the loop is the only code creating timers on the provider.
- **`ObservableTimeProvider.WaitUntilAsync(Func<ObservableTimeProvider, bool> condition, CancellationToken cancellationToken)`** waits until the condition holds, re-checking it each time a timer is created, re-scheduled, fired, or disposed. No polling and no real-time delay; the token is the bound.
- **`ObservableTimeProvider.WaitForTimersCreatedAsync(long count, CancellationToken cancellationToken)`** and **`WaitForTimersDisposedAsync(long count, CancellationToken cancellationToken)`** wait for the creation and disposal counts. A creation is signaled only once the inner provider has scheduled the timer, so an advance right after the wait is never too early for it.
- **`Assert.That(time).HasTimerScheduled(TimeSpan dueTime, int atLeast = 1)`** asserts that at least `atLeast` active timers carry `dueTime`, among any number of loops; `HasNextTimerDueApproximately` only sees the earliest timer.
- **`Assert.That(time).HasNoTimerScheduled()`** asserts that no active timer has a pending due time. An undisposed but disabled timer passes, unlike with `HasNoActiveTimers()`.
- **`Assert.That(time).HasTimerScheduledEventually(TimeSpan dueTime, ...)`** waits until a timer, or at least `atLeast` timers, carry `dueTime`, for example until both ping loops have armed their delay. Forms: `(dueTime, cancellationToken)`, `(dueTime, timeout, cancellationToken)`, `(dueTime, atLeast, cancellationToken)`, and `(dueTime, atLeast, timeout, cancellationToken)`.
- **`HasNoActiveTimersEventually(CancellationToken)`**, **`HasActiveTimersEventually(CancellationToken)`**, **`HasActiveTimerCountEventually(int, CancellationToken)`**, **`HasAtLeastActiveTimerCountEventually(int, CancellationToken)`**, and **`HasAtMostActiveTimerCountEventually(int, CancellationToken)`** wait bounded by the token only, typically the test's own.
- **`TimeRenderingHelpers.FormatScheduledTimerShortfall`** and **`FormatUnexpectedScheduledTimers`** render the failure messages of the due-time assertions.

### Changed

- **BREAKING:** binary only: assemblies compiled against 0.9.0 must be rebuilt. **`ObservableTimeProvider`** is no longer `sealed`, and its `TimeProvider` overrides are; every timer assertion now applies to a derived provider such as `ObservableFakeTimeProvider`, because the generated assertion extensions are generic over the provider type. Source that calls the assertions compiles unchanged, including the deprecated `pollingInterval` forms, which `EventuallyTimerAssertionExtensions` now declares; code compiled against 0.9.0 still calls the old non-generic extension methods and fails with `MissingMethodException` until it is rebuilt.
- **`HasNoActiveTimersEventually`**, **`HasActiveTimersEventually`**, **`HasActiveTimerCountEventually`**, **`HasAtLeastActiveTimerCountEventually`**, and **`HasAtMostActiveTimerCountEventually`** no longer poll every 10 ms: they re-check the active count each time a timer changes, so a disposal is seen when it happens. The `timeout` is still a real-time bound, and the outcome of every assertion is unchanged.
- **`ObservableTimeProvider`** publishes a timer's new schedule (`ActiveTimers`, `NextTimerDueTime`) only once the inner timer has applied the change, so a test that sees the new schedule and then advances the fake clock fires the timer. A change that the inner timer rejects (it throws, or returns `false` as for a disposed timer) now leaves the previous schedule in place, and `AdvanceAndSettleAsync` does not count it as an armed wait. When a callback changes its timer again while a change fires it (run now, then again later), the schedule of that later change is published, as the inner timer carries it. `Change` calls on one timer from several threads are applied one at a time, so the published schedule is always the one the inner timer applied last; a callback that the inner provider fires during a `Change` runs once that change is applied, before `Change` returns. If such callbacks throw, all of them still run and `Change` throws (one exception as it was thrown, several as an `AggregateException`); an exception from the inner timer's `Change` takes precedence.
- **`TimeAssertions`** (the core package) now depends on `Microsoft.Extensions.TimeProvider.Testing` 10.11.0 for `ObservableFakeTimeProvider`. `TimeAssertions.TUnit` already depended on it, so a TUnit consumer gets no new package.
- **`TUnit.Assertions`** and **`TUnit.Core`** minimum versions raised from 1.53.0 to 1.77.0, and **`Microsoft.Extensions.TimeProvider.Testing`** from 10.7.0 to 10.11.0.

### Deprecated

- **`HasNoActiveTimersEventually(timeout, pollingInterval, ...)`**, **`HasActiveTimersEventually(timeout, pollingInterval, ...)`**, **`HasActiveTimerCountEventually(count, timeout, pollingInterval, ...)`**, **`HasAtLeastActiveTimerCountEventually(count, timeout, pollingInterval, ...)`**, and **`HasAtMostActiveTimerCountEventually(count, timeout, pollingInterval, ...)`** are `[Obsolete]`: the wait no longer polls, so `pollingInterval` has no effect. They forward to the forms without it and will be removed in 0.11.0. A build that treats warnings as errors fails on them until the argument is removed. A non-positive `pollingInterval` no longer throws `ArgumentOutOfRangeException`. They keep source compatibility only: callers compiled against 0.9.0 need a rebuild (see Changed).

### Removed

- **BREAKING:** the five `*EventuallyAssertion` classes lost their constructors with a `pollingInterval` parameter, replaced by `(context, [count,] timeout, cancellationToken = default)` and `(context, [count,] cancellationToken)`. Only code that constructs these classes directly is affected; calls through `Assert.That(...)` are not.
- **BREAKING:** `EventuallyTimerAssertionExtensions` no longer declares the `(timeout, cancellationToken)` and `(count, timeout, cancellationToken)` overloads added in 0.8.0; the generated extensions take the same arguments. Only a call through the class name (`EventuallyTimerAssertionExtensions.HasNoActiveTimersEventually(...)`) is affected.

### Fixed

- **`ObservableTimeProvider`** documentation said that an inner provider never fires a timer while creating it. A `FakeTimeProvider` fires a timer that is due at once (a zero due time) during `CreateTimer`; the provider counts that fire correctly, and the documentation now says so.

**Upgrade:** remove the `pollingInterval` argument from the "eventually" timer assertions: `HasNoActiveTimersEventually(timeout, pollingInterval, ct)` becomes `HasNoActiveTimersEventually(timeout, ct)`, or `HasNoActiveTimersEventually(ct)` to wait as long as the test's token allows. To stop holding two objects, replace `new ObservableTimeProvider(fakeTime)` plus `fakeTime.Advance(...)` with one `ObservableFakeTimeProvider`.

## [0.9.0] - 2026-06-12: observe timer fires

Minor release. Adds fire observation to `ObservableTimeProvider`: a count of how many times timer callbacks ran, next to the existing leak and pending-due assertions. Purely additive.

### Added

- **`Assert.That(time).HasTimerFiredCount(int expected)`**, **`HasNoTimerFired()`**, and **`HasTimerFiredAtLeast(int count)`** assert how many times timer callbacks fired across every timer the provider created. `ObservableTimeProvider` now wraps each timer callback to count its fires. The count is cumulative and is not reset on disposal. With a `FakeTimeProvider`, a fire is counted each time test code advances fake time past a due or period boundary, which keeps the count deterministic. `ObservableTimeProvider.TimerFireCount` (cumulative) and `ActiveTimerInfo.TimesFired` (per timer) expose the same data on the framework-agnostic core.
- `ObservableTimeProvider.CreateTimer` now validates that the callback is non-null up front (`ArgumentNullException`), matching the rest of the surface, instead of deferring to the inner provider.

### Fixed

- Once a periodic timer fires, `NextTimerDueTime` (and the `HasNextTimerDueApproximately` / `HasPendingTimerDueWithin` assertions) now report the timer's period, since that is when the next callback is due. A fired one-shot timer is disabled and drops out of the pending-due calculation. Previously the due time stayed frozen at its creation value until an explicit `Change`.
- Corrected stale documentation that claimed the package "deliberately does not ship its own polling assertion": it has shipped `HasNoActiveTimersEventually` and its count-targeted siblings since `0.7.0`/`0.8.0`. The README and the `ActiveTimerAssertions` XML docs now point to those overloads for the asynchronous disposal race, reserving generic `Eventually` for arbitrary conditions.

## [0.8.1] - 2026-06-06: no library change, release-notes tooling only

Tooling release. No library API or behavior change.

**Upgrade (from 0.8.0):** `0.8.0` contained **source-breaking** changes that its published release notes did not surface:

- The `CancellationToken` parameter on `HasNoActiveTimersEventually` and `HasActiveTimerCountEventually` was renamed from `ct` to `cancellationToken`. A call that passed the token by name (`ct: token`) must become `cancellationToken: token`; positional calls are unaffected.
- `EventuallyTimerAssertionExtensions` moved from the `TimeAssertions.TUnit` namespace to `TUnit.Assertions.Extensions`. Code referencing the type by its full name must update the namespace; use through `Assert.That(...)` is unaffected.

See the 0.8.0 `BREAKING` section below for the full detail.

## [0.8.0] - 2026-06-05: bounded-count eventually assertions, CancellationToken naming convention

Minor release. Adds asynchronous lower-bound, upper-bound, and at-least-one active-timer assertions, completing the bounded-count set begun in `0.7.0`. Aligns the active-timer "eventually" assertions with the BCL `CancellationToken` naming and discoverability convention. Contains breaking changes (parameter rename and a namespace move).

### BREAKING

- The `CancellationToken` parameter on `HasNoActiveTimersEventually` and `HasActiveTimerCountEventually` is renamed from `ct` to `cancellationToken`, matching the BCL convention and the new bounded-count assertions. A call that passed the token by name (`ct: token`) must use `cancellationToken: token`; positional calls are unaffected.
- `EventuallyTimerAssertionExtensions` moved from the `TimeAssertions.TUnit` namespace to `TUnit.Assertions.Extensions`. Code that referenced the type by its full name must update the namespace; code that used the extension methods through `Assert.That(...)` is unaffected (and no longer needs `using TimeAssertions.TUnit;` for them).

### Added

- **`Assert.That(time).HasAtLeastActiveTimerCountEventually(count, timeout, ...)`** polls the live active-timer count until it is at least `count`. The asynchronous lower-bound sibling of the synchronous `HasAtLeastActiveTimerCount(count)` and the exact-count `HasActiveTimerCountEventually`: the right shape for an asynchronous registration wait where more than one timer may register, where the exact-count form would flake once an additional timer registers and the synchronous form would race a not-yet-registered timer.
- **`Assert.That(time).HasAtMostActiveTimerCountEventually(count, timeout, ...)`** polls until the active-timer count is at most `count`. The upper-bound sibling for "the active set settles to no more than N" without pinning the exact survivor count. `HasAtMostActiveTimerCountEventually(0, ...)` is equivalent to `HasNoActiveTimersEventually`.
- **`Assert.That(time).HasActiveTimersEventually(timeout, ...)`** polls until at least one timer is active. The asynchronous counterpart of `HasActiveTimers()` and a named shorthand for `HasAtLeastActiveTimerCountEventually(1, ...)`.
- Positional-`CancellationToken` sugar overloads for all three new assertions, matching the existing `(timeout, token)` and `(count, timeout, token)` shapes.

### Changed

- The positional-`CancellationToken` sugar (`EventuallyTimerAssertionExtensions`) now lives in the globally imported `TUnit.Assertions.Extensions` namespace, the same namespace the source generator emits the canonical extensions into, so the `(timeout, token)` / `(count, timeout, token)` forms are discoverable wherever the generated extensions are, without an extra `using TimeAssertions.TUnit;`.

## [0.7.0] - 2026-06-04: eventually and positive-count active-timer assertions

Minor release. Adds real-time "eventually" active-timer assertions for the asynchronous timer-disposal race a synchronous leak check cannot see, plus synchronous positive-count assertions to express a lower bound on the active set.

### Added

- **`Assert.That(provider).HasNoActiveTimersEventually(TimeSpan timeout, TimeSpan? pollingInterval = null, CancellationToken ct = default)`** (TUnit adapter) polls the live `ActiveTimerCount` on the real wall clock until it reaches zero, or the timeout elapses. A `BackgroundService` / `IHostedService` commonly disposes its timer on a continuation that runs after `StopAsync` returns to the caller, so a synchronous `HasNoActiveTimers()` check just after stop can still see the timer; the poll gives that continuation time to run. The condition is checked once before the first delay, so an already-clean provider passes without waiting. On timeout the failure names each surviving timer by its schedule with a grep-friendly `(count=N)` trailer.
- **`Assert.That(provider).HasActiveTimerCountEventually(int count, TimeSpan timeout, TimeSpan? pollingInterval = null, CancellationToken ct = default)`** (TUnit adapter) is the count-targeted sibling: polls until `ActiveTimerCount` equals `count`, for an active set that settles to a steady state on a background continuation. On timeout it renders the expected and actual counts with an `(expected=N, actual=M)` trailer plus the active timers' schedules.
- **`Assert.That(provider).HasActiveTimers()`** (TUnit adapter) passes when at least one timer is active: the positive-presence counterpart of `HasNoActiveTimers()` for the registration half of a leak test, without pinning the exact count. Source-generated via `[GenerateAssertion]`.
- **`Assert.That(provider).HasAtLeastActiveTimerCount(int count)`** (TUnit adapter) passes when the active count is at least `count`, for when a lower bound rather than an exact count is the natural expectation. On a shortfall it renders the required minimum and the actual count with a `(minimum=N, actual=M)` trailer plus the active timers' schedules. Source-generated via `[GenerateAssertion]`.
- **Positional-`CancellationToken` overloads** of `HasNoActiveTimersEventually` and `HasActiveTimerCountEventually` (TUnit adapter) let a token follow the timeout positionally while keeping the default poll interval, so the common case reads as `(timeout, ct)` / `(count, timeout, ct)` instead of the named `ct:` form. They forward to the canonical chain with `pollingInterval: null`; the token parameter has no default, so a bare `(timeout)` call stays unambiguous, matching TUnit's `WaitsFor` convention.
- **`TimeAssertions.TimeRenderingHelpers.FormatActiveTimerSurvivors(...)` and `FormatActiveTimerAtLeastShortfall(...)`** (framework-agnostic core) render the survivor list for the eventually-timeout messages and the at-least shortfall message, ordering survivors deterministically (by due time, then period) so the messages are snapshot-stable.

The poll uses a real `Task.Delay` loop against a wall-clock deadline rather than a fake-time advance: hosted-service timer disposal happens on a real asynchronous continuation, which a fake clock cannot drive. The default poll interval is 10 ms; supply your own via the optional `pollingInterval`. A canceled `CancellationToken` throws `OperationCanceledException` so the test is recorded as canceled rather than failed.

## [0.6.0] - 2026-06-03: active-timer leak and pending-timer due-time assertions

Minor release. Adds the family's first timer-leak assertions: `HasNoActiveTimers()` and `HasActiveTimerCount(int)` over a new framework-agnostic `ObservableTimeProvider` decorator, filling the gap `FakeTimeProvider` leaves open for hosted-service timer-disposal tests, plus pending-timer due-time assertions (`HasNextTimerDueApproximately()` / `HasPendingTimerDueWithin()`) that inspect a scheduled timer's due time without advancing the clock.

### Added

- **`TimeAssertions.ObservableTimeProvider`** (framework-agnostic core) is a `TimeProvider` decorator that tracks the `ITimer` instances created against it, exposing `ActiveTimerCount` and an `ActiveTimers` snapshot. Wrap any inner provider (typically a `FakeTimeProvider`) to detect timers that a `BackgroundService` / `IHostedService` started but did not dispose. Fills the gap [dotnet/extensions#7515](https://github.com/dotnet/extensions/issues/7515) leaves open (`FakeTimeProvider` does not surface its own timers). Reflection-free, AOT-compatible, and thread-safe.
- **`Assert.That(provider).HasNoActiveTimers()`** (TUnit adapter) is the canonical timer-leak check after a hosted service stops. On failure it names each surviving timer by the schedule it carries (`[dueTime=..., period=...]`; a one-shot timer renders as `period=one-shot`) with a grep-friendly `(count=N)` trailer, instead of reporting a bare integer. Source-generated via `[GenerateAssertion]`.
- **`Assert.That(provider).HasActiveTimerCount(int)`** (TUnit adapter) asserts the exact number of active timers, for the registration half of a disposal test. On mismatch it renders the expected and actual counts plus each active timer's schedule, with an `(expected=N, actual=M)` trailer. For an asynchronous disposal race, poll the upstream primitive instead: `await Assert.That(() => provider.ActiveTimerCount).Eventually(c => c == 0, timeout)`.
- **`TimeAssertions.ActiveTimerInfo`** (framework-agnostic core) is a readonly record struct describing a tracked timer's schedule (`DueTime`, `Period`), returned by `ObservableTimeProvider.ActiveTimers`.
- **`TimeAssertions.TimeRenderingHelpers.FormatActiveTimerLeak(...)` and `FormatActiveTimerCountMismatch(...)`** (framework-agnostic core) render the two failure messages above, ordering survivors deterministically (by due time, then period) so the messages are snapshot-stable.
- **`Assert.That(provider).HasNextTimerDueApproximately(TimeSpan expected, TimeSpan tolerance)`** (TUnit adapter) asserts that the next pending timer's due time is within `tolerance` of `expected`. The "next" timer is the one with the smallest due time among the enabled (non-infinite) active timers. The schedule is read from the timer without advancing the clock. On failure it names the expected and observed due times and the delta, or notes that no enabled timer was pending, with a grep-friendly `(expected=Xms, tolerance=Yms, actual=Zms, delta=Wms)` trailer. Source-generated via `[GenerateAssertion]`.
- **`Assert.That(provider).HasPendingTimerDueWithin(TimeSpan min, TimeSpan max)`** (TUnit adapter) asserts that the next pending timer's due time falls within the inclusive range `[min, max]`. Shares the same pending-timer capability as `HasNextTimerDueApproximately`; useful when a bound rather than a point estimate is the natural expectation. On failure it renders the range and observed due time, or notes that no enabled timer was pending, with a `(min=Xms, max=Yms, actual=Zms)` trailer.
- **`TimeAssertions.ObservableTimeProvider.NextTimerDueTime`** (framework-agnostic core) is a `TimeSpan?` read-only property exposing the smallest due time among the enabled active timers, or `null` when no enabled timer is pending. Timers whose due time is `Timeout.InfiniteTimeSpan` (disabled until re-armed) are excluded. Computed under the internal lock, so it is a consistent snapshot under concurrent timer activity. Reflection-free, AOT-compatible.
- **`TimeAssertions.TimeRenderingHelpers.FormatNextTimerDueMismatch(...)` and `FormatNextTimerDueOutOfRange(...)`** (framework-agnostic core) render the two failure messages above, including the no-pending-timer case.

## [0.5.0] - 2026-05-19: rate-limit assertion, OCE propagation, TUnit 1.45.8

Minor release. Adds the first rate-limit assertion (`WasInvokedAtMostOncePer`), fixes a latent cancellation-handling behavior in `WithinTimeBudget` / `WithinTimeBudgetCapturing` (external `OperationCanceledException` was wrapped as an assertion failure rather than propagated), and bumps the TUnit dependency to 1.45.8.

### Added

- **`RateLimitAssertions.WasInvokedAtMostOncePer(this IReadOnlyList<DateTimeOffset>, TimeSpan)`** asserts that consecutive timestamps in a recorded invocation log maintain at least the specified minimum interval. The first violating pair fails the assertion with a message naming the violating index, the observed gap, and the required minimum. Empty and single-element sequences pass trivially; the boundary case `gap == interval` passes. Source-generated via `[GenerateAssertion]` so the chain surface is `Assert.That(timestamps).WasInvokedAtMostOncePer(TimeSpan.FromSeconds(30))`.
- **`TimeAssertions.TimeRenderingHelpers.FormatRateLimitViolation(IReadOnlyList<DateTimeOffset>, int, TimeSpan, TimeSpan)`** renders the multi-line failure message for `WasInvokedAtMostOncePer` violations, with a grep-friendly fixed-unit parenthetical `(gap=Xms, minimum=Yms)` analogous to `FormatBudgetOverrun`'s `(elapsed=, budget=, overrun=)` trailer.

### Changed

- **BREAKING:** **`WithinTimeBudgetAssertion<T>` and `WithinTimeBudgetCapturingAssertion<T>`** now propagate external `OperationCanceledException` instead of wrapping it as an assertion failure. When a parent `[Timeout]` fires or the test runner cancels, the wrapped operation's `OperationCanceledException` flows through the assertion via `ExceptionDispatchInfo.Capture(...).Throw()` so the test is recorded as canceled, not failed. The capturing variant additionally skips invoking the capture callback on cancellation: a partial elapsed from a canceled operation would mislead consumers about the operation's real cost. Non-`OperationCanceledException` source exceptions continue to surface as `AssertionResult.Failed` exactly as before. Consumer tests that asserted `Throws<AssertionException>` against a canceled `WithinTimeBudget` chain must update to expect `Throws<OperationCanceledException>`.
- Bumped `TUnit` / `TUnit.Assertions` / `TUnit.Core` `1.44.0` -> `1.45.8` (and the external-consumer smoke-test pin). The 1.45 line adds `CancellationToken` overloads to upstream `Eventually` / `WaitsFor`; the cookbook section "Waiting for an asynchronous effect after `Advance(...)`" documents the CT-bearing variant. The packed `README.md` requirement line bumps to "TUnit 1.45.8 or later" accordingly.
- README gained an Entry-points subgroup and cookbook section for `WasInvokedAtMostOncePer()` (rate-limit assertions on invocation timestamps, paired with recorded log timestamps for the periodic-probe suppression-window pattern).

## [0.4.0] - 2026-05-13: TimelineRenderer, obsolete alias removal, upstream-Eventually migration cookbook

Minor release. Adds the first concrete renderer under the family-shared `*.Render` namespace convention, fulfils the v0.2.0 commitment to remove the renamed `HasAdvanced` / `HasAdvancedBy` aliases, and documents the canonical upstream polling pattern for consumers crossing async-state-machine boundaries after `FakeTimeProvider.Advance(...)`.

The originally-planned `Eventually(timeout, predicate)` polling primitive (deferred in v0.3.0) is **no longer scoped** for this package: `TUnit.Assertions` ships the same surface as a built-in extension method (`Assert.That(getter).Eventually(assert => assert.IsEqualTo(expected), TimeSpan.FromSeconds(5))`, alias for `WaitsFor`, available since TUnit v1.13.69). A sibling family-side implementation would fragment the polling surface for no net consumer benefit.

### Added

- **`TimeAssertions.Render.TimelineRenderer.Render(DateTimeOffset epoch, IReadOnlyList<TimelineEvent> events)`** renders a sequence of `(Timestamp, Label)` events as deterministic multi-line text suitable for snapshot comparison. Each event renders as `+{deltaMs}ms label` (or `-{absDeltaMs}ms label` for events before the epoch); empty input renders as `string.Empty`. The renderer preserves input order verbatim, including ties on `Timestamp`: caller sorts.
- **`TimeAssertions.Render.TimelineEvent(DateTimeOffset Timestamp, string Label)`** value type (record struct) consumed by the renderer. `Label` is non-null by contract.
- Pairs naturally with `Assert.That(rendered).MatchesSnapshot()` from the sibling `SnapshotAssertions.TUnit` package. The two-line composition is deliberate: `TimeAssertions` does not take a hard dependency on `SnapshotAssertions.TUnit`, so consumers who do not snapshot are unaffected.

### Changed

- New cookbook section "Pinning the moment-graph of a multi-event sequence" in `README.md`: pairs `TimelineRenderer.Render(epoch, events)` with `MatchesSnapshot()` from `SnapshotAssertions.TUnit` and explains why no in-package chain wrapper ships.
- New cookbook section "Waiting for an asynchronous effect after `Advance(...)`" in `README.md`: documents the upstream `Assert.That(getter).Eventually(...)` polling pattern as the canonical replacement for the `Advance` + fixed-yield + `Assert` shape.
- Bumped `Microsoft.Extensions.TimeProvider.Testing` `10.5.0` -> `10.6.0` (verified against [dotnet/extensions#7515](https://github.com/dotnet/extensions/issues/7515); the `HasActiveTimers` proposal remains open, so no new API surface is unlocked by this bump).
- Bumped `Microsoft.SourceLink.GitHub` `10.0.203` -> `10.0.300`.

### Removed

- **`HasAdvanced(this FakeTimeProvider, TimeSpan)`**: the `[Obsolete]` alias carried since v0.2.0 is removed. Migrate to `HasAdvancedExactly(this FakeTimeProvider, TimeSpan)` via search-and-replace.
- **`HasAdvancedBy(this FakeTimeProvider, TimeSpan, TimeSpan)`**: the `[Obsolete]` alias carried since v0.2.0 is removed. Migrate to `HasAdvancedApproximately(this FakeTimeProvider, TimeSpan, TimeSpan)` via search-and-replace.

## [0.3.0] - 2026-05-12: failure-message enrichment, cold-start cookbook

Minor release. Surfaces the grep-friendly elapsed / budget / overrun tuple in every `WithinTimeBudget` failure message and adds a cookbook section for the first-fixture cold-start tax.

### Added

- **`TimeRenderingHelpers.FormatBudgetOverrun`** now appends a grep-friendly uniform-millisecond suffix to its rendered output: `(elapsed=Xms, budget=Yms, overrun=Zms)`. Surfaces in every `WithinTimeBudget` / `WithinTimeBudgetCapturing` failure message and lets CI log scrapers and triage tooling extract the three numbers without parsing the human-readable prose. Behavior-only change to the existing public method; signature unchanged.

### Changed

- New cookbook section "Accommodating first-fixture cold-start" in `README.md`: documents the JIT + DI container build + hosted-service startup tax that pads the first invocation in a freshly-created TUnit fixture, with budget-with-margin and warm-up-call patterns (the latter paired with `WithinTimeBudgetCapturing` for steady-state observability).
- Bumped `TUnit` / `TUnit.Assertions` / `TUnit.Core` `1.43.11` -> `1.44.0`.

## [0.2.0] - 2026-05-07: naming symmetry, elapsed capture, dependency refresh

Feature release. Lockstep version bump for both packages; ApiCompat baseline pinned to 0.1.0.

### Added

- **`HasAdvancedExactly` / `HasAdvancedApproximately`** on `FakeTimeProvider`. Renamed from `HasAdvanced` / `HasAdvancedBy` for symmetry with the rest of the family ("Exactly" vs "Approximately" makes the bounds intent explicit). The original names remain as `[Obsolete]` aliases through v0.3.x and are removed in v0.4.0.
- **`WithinTimeBudgetCapturing(TimeSpan, Action<TimeSpan>)`**: capturing variant of `WithinTimeBudget`. Same wall-clock budget behavior, plus an `Action<TimeSpan>` callback that always receives the measured elapsed (whether the budget was met, exceeded, or the source threw). Useful for tests that need to surface the observed timing in their failure diagnostic before the budget-overrun assertion exception propagates.

### Changed

- Bumped `TUnit` / `TUnit.Assertions` / `TUnit.Core` `1.43.2` -> `1.43.11`.
- Bumped `Microsoft.Extensions.TimeProvider.Testing` `9.5.0` -> `10.5.0`.
- Bumped `Microsoft.SourceLink.GitHub` `8.0.0` -> `10.0.203`.

### Deprecated

- **`HasAdvanced` and `HasAdvancedBy` carry `[Obsolete(error: false)]`.** Two-minor cycle: aliases live through v0.3.x; the v0.4.0 release removes them. Migrate via search-and-replace by name across the test suite.

## [0.1.0] - 2026-05-07: initial release, TUnit-side assertions for TimeProvider-based testable time

First public release, positioned as the TUnit assertion package for projects committed to `TimeProvider`-based testable time. Two packages ship in lockstep: `TimeAssertions` (framework-agnostic core, BCL-only) and `TimeAssertions.TUnit` (TUnit adapter, which transitively ships `Microsoft.Extensions.TimeProvider.Testing`'s `FakeTimeProvider`). Net 10, AOT-compatible, trimmable, no runtime reflection.

### Added

- **`TimeRenderingHelpers`** (framework-agnostic core): formatting utilities for elapsed durations and budgets in failure-message context. Pure, allocation-conscious.
- **`HasAdvanced(TimeSpan total)`** / **`HasAdvancedBy(TimeSpan total, TimeSpan tolerance)`** (TUnit adapter): assert that the fake provider's current time differs from its construction-time start by exactly `total`, or within `tolerance`. Sanity check for `Advance` / `SetUtcNow` calls in test setup.
- **`HasUtcNow(DateTimeOffset expected)`** / **`HasUtcNowApproximately(DateTimeOffset expected, TimeSpan tolerance)`** (TUnit adapter): assert that `fakeTime.GetUtcNow()` equals the expected moment exactly, or within `tolerance`.
- **`IsRecent(TimeSpan window, TimeProvider? timeProvider = null)`** (TUnit adapter): asserts the timestamp is within the last `window` relative to the supplied `TimeProvider`'s notion of "now"; defaults to `TimeProvider.System` when omitted. Distinct from TUnit core's `IsInPast()` / `IsInFuture()`, which always use the system clock.
- **`IsBeforeNow(TimeProvider timeProvider)`** / **`IsAfterNow(TimeProvider timeProvider)`** (TUnit adapter): strict before-now / after-now checks against the supplied time provider.
- **`WithinTimeBudgetAssertion<T>`** (TUnit adapter): chain extension generating the `WithinTimeBudget(TimeSpan)` assertion. The wall-clock duration captured by TUnit's `EvaluationMetadata<T>.Duration` is compared against the budget; the assertion fails if exceeded. It is post-facto measurement, not cancellation, and composes with any behavioral assertion via `.And`:

  ```csharp
  await Assert.That(asyncOp)
      .IsEqualTo(expectedResult)
      .And.WithinTimeBudget(TimeSpan.FromMilliseconds(500));
  ```

- **AOT-compatible, trimmable, no runtime reflection** in the assertion path.

[unreleased]: https://github.com/JohnVerheij/TimeAssertions.TUnit/compare/v0.14.0...HEAD
[0.14.0]: https://github.com/JohnVerheij/TimeAssertions.TUnit/compare/v0.13.0...v0.14.0
[0.13.0]: https://github.com/JohnVerheij/TimeAssertions.TUnit/compare/v0.12.0...v0.13.0
[0.12.0]: https://github.com/JohnVerheij/TimeAssertions.TUnit/compare/v0.11.1...v0.12.0
[0.11.1]: https://github.com/JohnVerheij/TimeAssertions.TUnit/compare/v0.11.0...v0.11.1
[0.11.0]: https://github.com/JohnVerheij/TimeAssertions.TUnit/compare/v0.10.0...v0.11.0
[0.10.0]: https://github.com/JohnVerheij/TimeAssertions.TUnit/compare/v0.9.0...v0.10.0
[0.9.0]: https://github.com/JohnVerheij/TimeAssertions.TUnit/compare/v0.8.1...v0.9.0
[0.8.1]: https://github.com/JohnVerheij/TimeAssertions.TUnit/compare/v0.8.0...v0.8.1
[0.8.0]: https://github.com/JohnVerheij/TimeAssertions.TUnit/compare/v0.7.0...v0.8.0
[0.7.0]: https://github.com/JohnVerheij/TimeAssertions.TUnit/compare/v0.6.0...v0.7.0
[0.6.0]: https://github.com/JohnVerheij/TimeAssertions.TUnit/compare/v0.5.0...v0.6.0
[0.5.0]: https://github.com/JohnVerheij/TimeAssertions.TUnit/compare/v0.4.0...v0.5.0
[0.4.0]: https://github.com/JohnVerheij/TimeAssertions.TUnit/compare/v0.3.0...v0.4.0
[0.3.0]: https://github.com/JohnVerheij/TimeAssertions.TUnit/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/JohnVerheij/TimeAssertions.TUnit/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/JohnVerheij/TimeAssertions.TUnit/releases/tag/v0.1.0

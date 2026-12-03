# Issues found by unit testing

Application source files were left unchanged. Failing tests remain enabled and use the expected behavior described below.

Recorded run on December 3, 2026, Windows x64, .NET SDK 10.0.403:

```powershell
.\test.ps1 -NoRestore
```

| Suite | Passed | Failed | Total |
| --- | ---: | ---: | ---: |
| New unit tests | 199 | 3 | 202 |
| Existing regression checks | 40 | 0 | 40 |
| Combined | 239 | 3 | 242 |

Build: zero warnings and zero errors. Exit code: `1`, reflecting the three active failing tests. Full per-test results and stack traces are saved to `.build/test-results.json`. Restore from NuGet was unavailable in the restricted execution environment, so dependencies were restored from the existing local cache before this run; this is an environment limitation, not an application test failure.

## Repeated controller disposal throws

- Test: `ControllerUnitTests.ControllerDisposalIsIdempotentAfterAnOperation`
- Reproduce: `dotnet run --project WhatIfGa.Tests -- --filter ControllerDisposalIsIdempotentAfterAnOperation`
- Trigger: create an `AppController`, complete `LoadAsync()`, then call `Dispose()` twice.
- Expected: repeated cleanup completes without an exception.
- Observed: the second call throws `ObjectDisposedException` because `Cancel()` uses a previously disposed `CancellationTokenSource`.
- Location: `WhatIfGa/Services/AppController.cs`, `Cancel()` and `Dispose()`.
- Impact: code that performs cleanup more than once can throw during shutdown. This test uses the usual idempotent cleanup expectation for `IDisposable`; it does not show that the existing window currently disposes twice.

## Saving a null usage record bypasses validation

- Test: `StorageUnitTests.NullUsageRecordSaveReportsValidationError`
- Reproduce: `dotnet run --project WhatIfGa.Tests -- --filter NullUsageRecordSaveReportsValidationError`
- Trigger: call `DataManager.SaveAsync()` with a valid reading followed by a null record.
- Expected: `InvalidDataException`, consistent with other invalid saved readings and the explicit null-record check in `UsageValidation.GetErrors()`.
- Observed: sorting accesses the null record's timestamp and throws `NullReferenceException` before validation can report it.
- Location: `WhatIfGa.Core/Services/DataManager.cs`, `SaveAsync()`.
- Impact: this public storage API reports an unexpected exception for malformed in-memory input. The normal CSV/XLSX validation paths do not produce null records; this is not evidence of data loss or a normal import failure.

## Empty scenarios ignore an already-cancelled token

- Test: `CoreUnitTests.Scenario_CancelledEmptyInputStillHonorsCancellation`
- Reproduce: `dotnet run --project WhatIfGa.Tests -- --filter Scenario_CancelledEmptyInputStillHonorsCancellation`
- Trigger: call `UsageScenario.Apply()` with empty input and an already-cancelled token.
- Expected: `OperationCanceledException`, consistent with the other cancellable calculation entry points.
- Observed: it returns an empty result successfully because cancellation is checked only inside the reading loop.
- Location: `WhatIfGa.Core/Models/UsageScenario.cs`, `Apply()`.
- Impact: a caller cannot distinguish cancellation from successful empty processing in this edge case. No energy calculation is wrong. This is a cancellation-consistency expectation inferred from the other APIs; the method's documentation does not explicitly promise cancellation for empty input.

See [TESTING.md](TESTING.md) for full-suite commands, test scope, and results format. Passing tests do not prove the absence of other defects, and visual UI behavior is outside the measured scope of this suite.

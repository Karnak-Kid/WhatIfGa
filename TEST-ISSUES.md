# Unit-test findings and fixes

## Restored fixes

The fixes and regression tests were reapplied to the updated `main` checkout at `2e75e66`. The rate-plan and storage tests pulled from origin were preserved. The original failure reproductions retain their expected behavior.

| Requested issue | Fix |
| --- | --- |
| 1. Repeated controller disposal | A disposal guard releases the cancellation source once and clears its reference. Repeated disposal is harmless; new operations on a disposed controller are rejected. |
| 2. Sorting null readings before validation | `SaveAsync()` copies and validates the input before sorting. Invalid data is rejected before creating temporary files or changing saved history. |
| 3. Rounded scenario history | Decimal percentages use `G` formatting, preserving full precision and the current culture. Calculations already used the decimal inputs; history now matches them. |
| 4. Silently chosen conflicting columns | Shared CSV/XLSX header validation rejects multiple columns for the same recognized role and competing timestamp layouts, with source-location diagnostics. Unrelated extra columns remain supported. |
| 5. Missing saved fields become defaults | Deserialization requires timestamp and kWh constructor arguments. Incomplete readings produce a visible invalid-data error. Explicit zero values, optional temperatures, and valid version-one snapshots remain supported. |
| 6. Default-style Excel dates | Numeric date cells without an explicit style use workbook style zero. No-style workbooks retain numeric handling; explicit invalid style references are still rejected. |
| 7. Cancel during file selection is ignored | The view-model cancellation scope starts before opening the picker and is linked to later controller work. A path returned after cancellation is discarded before importing usage or replacing a bill-history draft. Subsequent operations get fresh scopes. |
| 8. Rejected recalculations mix results | Both cost lists are calculated locally and published only after both calculations succeed and cancellation is checked. Rejection preserves the previous successful pair. |

The two other recorded failures are also addressed: empty scenarios honor cancellation, and bill-history rows missing Description are rejected with their source line instead of silently merging periods.

Native picker lifetime: the app waits for the existing dialog to settle and discards a cancelled selection. It does not forcibly close an operating-system dialog, and competing commands stay disabled during that wait.

## Verification

Verified after reapplying to the updated checkout: **290/290 tests passed**, with zero build warnings or errors and exit code `0`. The restored test names exactly match the previously verified suite.

```powershell
.\test.ps1 -NoRestore -Results .build/reapplied-test-results.json
```

The full suite contains 290 tests: 250 unit/behavioral tests and 40 existing regression checks. Results are saved to `.build/reapplied-test-results.json`.

Coverage includes repeated disposal, disposal during selection, retry after cancellation/errors, decimal precision across cultures, saved-file preservation and compatibility, visible errors for incomplete readings, import ambiguity diagnostics, both Excel date systems, and rejected scenario recalculations.

The early-1900 Excel fixture gives the timestamp a date style and kWh a general numeric style. Its date expectations are unchanged; the fixture's prior date format for the kWh cell conflicted with the corrected default-style interpretation.

## Historical audit before fixes

The following sections describe the previous behavior. Application source was unchanged during that audit; these failures have since been fixed.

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

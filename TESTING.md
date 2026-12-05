# Running the tests

Install the .NET 10 SDK, then run commands from the repository root. The first build restores the application's existing Avalonia dependencies from NuGet. No additional test packages, Excel installation, browser, or desktop session are needed.

```powershell
.\test.ps1
```

The PowerShell script builds the tests, runs both suites, and saves `.build/test-results.json`. It uses local SDK state under `.build/dotnet` when `DOTNET_CLI_HOME` is unset. It also works when launched from another directory. If PowerShell blocks local scripts, use the direct .NET command below.

```sh
dotnet run --project WhatIfGa.Tests -- --results .build/test-results.json
```

The project retains its dependency-free executable test runner. Use `dotnet run`, rather than `dotnet test` or Visual Studio Test Explorer, to execute it. All tests continue running after an individual failure. No failing application behavior is corrected or marked as passing by the runner.

## Selecting tests

```powershell
# List every test without executing it.
.\test.ps1 -List

# Run just the new focused unit tests.
.\test.ps1 -Suite unit

# Run the pre-existing 40 regression checks.
.\test.ps1 -Suite regression

# Match any part of a test name (case insensitive).
.\test.ps1 -Filter "Billing"

# Reuse restored packages when working offline.
.\test.ps1 -NoRestore

# Keep a separate result file for a selected run.
.\test.ps1 -Filter "Scenario" -Results .build/scenario-results.json
```

Equivalent direct commands work on Windows, macOS, and Linux:

```sh
dotnet run --project WhatIfGa.Tests -- --list
dotnet run --project WhatIfGa.Tests -- --suite unit
dotnet run --project WhatIfGa.Tests -- --suite regression
dotnet run --project WhatIfGa.Tests -- --filter Billing
dotnet run --project WhatIfGa.Tests -- --help
```

Arguments after `--` belong to the test runner. `--suite` accepts `all`, `unit`, and `regression`; the default is `all`. A filter that matches no tests is an error, so a misspelled name cannot produce a successful empty run.

## Results and known failures

Each test prints `PASS` or `FAIL` with its suite and name. Failures include exception details and stack traces. The final summary lists all failing tests. JSON reports include the UTC start time, total/passed/failed counts, suite, duration, and error details for every test. Exit codes are:

| Code | Meaning |
| --- | --- |
| `0` | All selected tests passed, or tests were successfully listed. |
| `1` | At least one test failed. |
| `2` | Invalid runner arguments, no matching tests, or an unwritable results report. |

Build/restore failures also stop the script with the SDK's nonzero exit code. The saved report is generated only after tests execute; check its timestamp rather than relying on an old file after a build failure. [TEST-ISSUES.md](TEST-ISSUES.md) records the fixes and the tests that verify them. Regression tests remain enabled to detect any recurrence.

## Coverage and boundaries

The focused unit tests exercise:

- Core models, validation, billing dates and schedules, scenarios, estimate summaries, rate comparison, and all four implemented rate plans.
- CSV/XLSX import, bill-history import, local usage and billing-schedule persistence, synthetic sample data, and Eastern daylight-saving coverage rules.
- Commands, controller operations, view-model state and formatting, billing/scenario workflows, chart data and control properties, and view lookup.

| Test file | Focused tests |
| --- | ---: |
| `CoreUnitTests.cs` | 57 |
| `RateUnitTests.cs` | 27 |
| `ImportUnitTests.cs` | 36 |
| `StorageUnitTests.cs` | 19 |
| `CommandUnitTests.cs` | 12 |
| `ControllerUnitTests.cs` | 13 |
| `DesktopUnitTests.cs` | 38 |
| `BillingBehaviorTests.cs` | 4 |
| `DesktopBehaviorTests.cs` | 6 |
| `ImportBehaviorTests.cs` | 10 |
| `CoreFixTests.cs` | 6 |
| `DesktopFixTests.cs` | 9 |
| `ImportFixTests.cs` | 12 |
| `FixWorkflowTests.cs` | 1 |
| Total unit tests | 250 |

Together with the 40 existing regression checks, the default run executes 290 tests. See [TEST-ISSUES.md](TEST-ISSUES.md) for the current verification result and resolved findings.

```powershell
# Verify everything and keep a separate report of the fixes.
.\test.ps1 -NoRestore -Results .build/fix-test-results.json

# Run just the 20 focused behavioral regression checks.
.\test.ps1 -NoRestore -Filter BehaviorTests
```

The existing regression checks also exercise full import/comparison/scenario workflows, malicious or malformed workbook inputs, culture independence, data preservation, and a full-year calculation performance check. Focused unit tests use independently calculated expectations, boundaries, and invariants; larger workflow checks remain labeled `regression`.

This is broad behavioral coverage, not a measured claim of 100% line or branch coverage. Native window startup and shutdown, operating-system file dialogs, chart drawing and pointer/keyboard rendering, platform packaging, and the historical experiments under `console-work/` require separate UI/manual or platform tests. They are not part of the solution's application logic tested here. Rate expectations verify the rates already encoded in the application; they do not certify current utility tariffs.

Tests create synthetic files under `.build/tests/` with unique directories and remove their own fixtures afterward. They use explicitly supplied temporary storage locations rather than your app's saved usage. Tests run sequentially because some checks temporarily change the current culture or exercise shared UI framework state.

## Optional checks against supplied files

These are extra checks, not required fixtures for the normal suite:

```sh
dotnet run --project WhatIfGa.Tests -- --verify-georgia-power path/to/export.csv path/to/export.xlsx
dotnet run --project WhatIfGa.Tests -- --verify-bill-history path/to/bills.xlsx
```

Each command runs the normal suite and adds the supplied-file check. These checks read the supplied files and use disposable test storage.

## Adding tests

Add a C# file to `WhatIfGa.Tests`, use the `WhatIfGa.Tests` namespace, and put `[UnitTest]` on a public static parameterless method returning `void` or `Task`. The runner discovers it automatically. Use `TestAssert` for assertions and `TestDirectory` for disposable synthetic files. Prefer one behavior per test, with a name that explains the expected result. When a bug is discovered, preserve the correct expectation and fix the application when authorized; do not weaken an assertion to hide a failure.

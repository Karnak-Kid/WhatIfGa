# Wattif GA

Compare Georgia Power rate plans using hourly electricity readings and explore what-if scenarios.

## Build and run from source

Install the .NET 10 SDK for your operating system, then clone or download and extract this repository. Open a terminal in the repository root and run:

```sh
dotnet build WhatIfGa.sln
dotnet run --project WhatIfGa --no-build
```

On Linux, the app uses an X11 or XWayland desktop. See [Avalonia Linux dependencies](https://docs.avaloniaui.net/docs/deployment/linux) for required system libraries.

## Publish your own build

Use the .NET 10 SDK to create a Release build for your operating system and processor. From the repository root, this example publishes for Windows x64:

```sh
dotnet publish WhatIfGa/WhatIfGa.csproj -c Release -r win-x64 --self-contained true -o artifacts/win-x64
```

For another platform, replace `win-x64` in both the runtime and output arguments:

| Platform | Runtime identifier |
| --- | --- |
| Windows x64 | `win-x64` |
| Mac with Apple silicon | `osx-arm64` |
| Mac with Intel processor | `osx-x64` |
| Linux x64 | `linux-x64` |

The output folder contains the application, its dependencies, and the .NET runtime. Keep the whole folder together. Launch `WhatIfGa.exe` on Windows, or open a terminal in the output folder and run `./WhatIfGa` on macOS or Linux. If needed on macOS or Linux, run `chmod +x WhatIfGa` first.

## Run the tests

With the .NET 10 SDK installed, open PowerShell in the repository root:

```powershell
.\test.ps1
```

This builds the project, runs all unit and regression tests, prints every failure, and saves details to `.build/test-results.json`. The command returns exit code `1` when tests fail. See [TEST-ISSUES.md](TEST-ISSUES.md) for the fixes and their verification results.

To list tests, run only unit tests, or select tests by name:

```powershell
.\test.ps1 -List
.\test.ps1 -Suite unit
.\test.ps1 -Filter "Billing"
```

The cross-platform command is `dotnet run --project WhatIfGa.Tests -- --results .build/test-results.json`. This project uses its existing dependency-free executable test runner; `dotnet test` does not execute this suite. See [TESTING.md](TESTING.md) for options and coverage, and [TEST-ISSUES.md](TEST-ISSUES.md) for the findings from the recorded run.

## Import the Excel workbook

1. Open Wattif GA and select **Import usage**.
2. Select [Watt-If_Test-Data.xlsx](TestData/Watt-If_Test-Data.xlsx) in the repository's `TestData` folder.
3. Use **Overview** to compare estimates. Open **Import report** to check warnings or errors.

The workbook should contain one row per local hour with `Hour` or `Timestamp` and `kWh` columns. `Temp` is optional. You can also import a CSV in the same format. Excel is optional. Imported usage is saved locally. Select **Load sample year** to try the app before importing data.

For a separate bill-history workbook, go to **Bill details → Billing periods → Import bill history**. Review the inferred dates, then select **Apply billing periods**.

## Completed features

- **Usage charts and validation.** View monthly consumption and average usage by hour. The app checks imported CSV and Excel files and flags gaps in the readings.
- **Rate plan comparison.** Compare Residential Service, Smart Usage, Overnight Advantage, and Nights & Weekends using the supplied rates. Smart Usage includes a demand charge based on the highest recorded hour in each billing period.
- **Billing estimates.** Use calendar months, an estimated closing day, or actual bill dates. Bill details show how each charge was calculated and how much of the period is covered by the readings.
- **What-if scenarios.** Model a reduction in electricity use or shift usage to different hours. Compare the resulting costs with the original estimate for the selected plan.

Estimates exclude service charges, fuel adjustments, riders, and taxes. The plan list marks FlatBill, PrePay, and Pay by Day as unavailable.

## AI Use Disclaimer

AI was used to generate the user interface, the import functionality and the algorithms that calculate the Georgia power rate plans. Manual testing was done to verify the accuracy of the calculated output and the integrity of the GUI.

# ZapQ PDF printing for Windows

1. [Install the module](https://docs.zapq.io/guides/external-runner-modules) on a Windows x64 .NET runner. Give the service account permission to print.
2. Add the Windows printer name to `allowedPrinters` in [Config/printing.json](examples/printing.json). Run `printing-get-printers` with `{}` to verify it.
3. Run `printing-print-pdf` with your printer name and an unencrypted PDF encoded as Base64 (up to 2 MiB and 20 pages).

```json
{"printerName":"Office A4","pdfBase64":"<Base64>","scaleMode":"Fit"}
```

Only `printerName` and `pdfBase64` are required. `Fit` scales to the printable area. The default is `ActualSize`.

`Queued` means Windows accepted the job. Check the printer before retrying to avoid duplicate copies.

<details>
<summary><strong>Printer setup and verification</strong></summary>

### Configure one runner

1. Install a non-interactive Windows queue accessible to the service account. Verify its media size, orientation and DPI with a test label. The module excludes interactive file targets except for the explicitly configured Microsoft PDF queue below.
2. Copy `examples/printing.json` to `Config/printing.json` under the runner installation. Replace the sample queue with the exact installed name. An empty allowlist disables printing. The timeout must be 1–600 seconds.
3. Grant the service account read access to the settings and permission to print to the configured queue.
4. Install the ZIP using the [module deployment guide](https://docs.zapq.io/guides/external-runner-modules). Run `printing-get-printers` with `{}` and verify the queue name before printing.

For a physical printer, the only module configuration file is `Config/printing.json`. The timeout defaults to 120 seconds. Replace the sample queue name with the exact Windows name.

```json
{
  "allowedPrinters": ["Office A4"]
}
```

When upgrading from a version that used SQLite, leave the old database in place if you need it for rollback. This version ignores it. Review pending retries before switching versions, because previously submitted jobs can print again.

### Hardware acceptance

Verify operation under the service account without a signed-in operator. Measure the ruler, check all four edges, scan the barcode, test pause and resume, and confirm page order with multiple copies. A simulated queue cannot verify these checks.

</details>

<details>
<summary><strong>Pipeline methods, limits and job status</strong></summary>

### Pipeline methods

| Method | Input | Result |
| --- | --- | --- |
| `printing-get-printers` | `{}` | Accessible configured queues with `printerName` and `isDefault`. A spooler failure fails the step. |
| `printing-preview-pdf` | Only `pdfBase64` containing a trusted test PDF. Requires the desktop listener. | `status` of `PreviewRequested` and `pages`. |
| `printing-print-pdf` | Required `printerName` and standard `pdfBase64`. See [complete example](examples/input.json). | [Example result](examples/output.json) with the step ID, Windows job number, page count and copies. |
| `printing-get-print-job-status` | `{"jobId":"ece00cf5-7d7a-48aa-9ef7-0285a3b4e5e1"}` using the original print step ID | Current status of the first matching job in the allowed Windows queues. |

Use an optional technical `documentName` of up to 60 characters without personal data. Windows receives a marker derived from the step ID plus this name. Supply `paperWidthMm` and `paperHeightMm` together in millimeters with 0.1 mm precision, or omit both to use queue settings. The optional `orientation` accepts `Portrait` or `Landscape`. Sizes describe the stock before rotation. The default `scaleMode` is `ActualSize`. It rejects any page that would exceed the printable area, including blank margins. Choose `Fit` to scale proportionally and center each page.

The limits are 2 MiB decoded PDF, 20 input pages, 1–10 copies (default 1), 50 printed pages, 40 million pixels per page and 512 MiB per worker. Encrypted files are rejected. Keep production PDFs out of test fixtures. Access to pipeline history matters because the platform can persist the input including the Base64 payload.

### Retries and status

Every call to `printing-print-pdf` can submit a new print job, including retries with the same `jobId`. The module keeps no print history and performs no automatic retries. If delivery is uncertain, it reports `OutcomeUnknown`. Retrying may print extra copies.

`Queued` confirms handoff to Windows. To check a job, pass its original `jobId` to `printing-get-print-job-status`. The worker matches the document marker in the currently visible, allowed queues. If several attempts are still visible, it returns the first match with its printer name, Windows job number, `submissionStatus` of `Queued` and current `queueStatus`.

If no matching job is visible, `queueStatus` is `NotInQueue`, `submissionStatus` is `Unknown`, and both `printerName` and `printJobId` are null. A job that left the queue may have completed or been cancelled. Only a physical check can confirm the result.

</details>

<details>
<summary><strong>Testing and PDF preview</strong></summary>

### Try it without a printer

Open `Zapqio.Runner.Module.Printing.slnx` in Visual Studio and select `LocalRunner` as the startup project. Running it with no arguments uses the single-page sample. The local program renders the PDF with PDFium and simulates the print queue. No database or printer is required.

From the repository root on Windows, run the following PowerShell commands.

```powershell
$project = "tools/LocalRunner/LocalRunner.csproj"
dotnet run --project $project -- list
$id = [guid]::NewGuid()
dotnet run --project $project -- examples/input.json $id
dotnet run --project $project -- examples/input.json $id
dotnet run --project $project -- status $id
```

Both attempts submit a separate job, even with the same step ID. The simulator removes finished jobs immediately, so the status query returns `NotInQueue`. Sample PDFs in `examples` contain a 50 mm ruler, orientation mark and Code 128 barcode on 100 × 150 mm stock. Use `labels.pdf` to check the page order A, B for each copy.

### Preview a PDF on the runner desktop

Use this optional mode with trusted test files only. It opens the original PDF in the signed-in user's default viewer. It bypasses the Windows print spooler. It cannot confirm paper size, scaling or print quality. Each new preview request can open a new window.

1. Sign in on the runner computer. Run the following in a normal PowerShell window in the module repository. Replace the service name if necessary. The service must use its Windows virtual service account.

   ```powershell
   dotnet run --project tools/LocalRunner/LocalRunner.csproj -c Release -- preview ZapqioRunner
   ```
2. Set the optional `previewUserSid` in the runner's `Config/printing.json` to the Windows SID printed by the listener. Keep the existing `allowedPrinters` array. An empty array works for preview. Omitting `previewUserSid` disables preview.
3. Deploy the module ZIP. Keep the listener running in the desktop session. Limit permission to run this pipeline to trusted users. For a test, send just the `pdfBase64` field from [the example](examples/input.json) to `printing-preview-pdf`.
4. Press Ctrl+C to stop the listener. Start it again after signing in. The module reports `PreviewUnavailable` if there is no listener and `PreviewUserMismatch` if the pipe owner differs from the configured SID.

The worker checks the PDF with PDFium and transfers it over a local named pipe. Only the desktop listener writes the copy, under `%LOCALAPPDATA%\Zapqio\PrintPreview`. It attempts to remove preview files older than 24 hours when the next document arrives. Remove any remaining copies manually when you finish testing. A successful response means Windows accepted the open request. The viewer may still need user interaction.

### Microsoft Print to PDF

To print through the Windows PDF driver without a Save As dialog, create an output directory on the runner computer. Grant the service account permission to write there and restrict access to the intended operators. For this queue alone, use the following `Config/printing.json`.

```json
{
  "allowedPrinters": ["Microsoft Print to PDF"],
  "pdfOutputDirectory": "C:\\Zapqio\\Printed",
  "timeoutSeconds": 120
}
```

The queue must have the standard name, use the Microsoft Print to PDF driver and connect to `PORTPROMPT:`. It is unavailable without an existing absolute output directory on a drive. Other interactive targets remain excluded.

Call `printing-print-pdf` with `printerName` set to `Microsoft Print to PDF` and the document in `pdfBase64`. Omit the paper dimensions to use the driver's configured paper. The worker sets the output file to `ZQ-<jobId without hyphens>.pdf` in the configured directory. The caller cannot supply a path. This operation prints rendered pages, so the resulting file can differ from the input. The spooler may finish writing after the step returns `Queued`. Check the completed file before using it. The module does not remove printed PDFs. If that path already exists, the worker returns `PdfOutputExists`.

</details>

<details>
<summary><strong>How it works and how to build it</strong></summary>

The module runs inside the .NET External Runner on Windows x64. Each operation starts a short-lived worker. PDFium renders PDF pages from memory and GDI sends one job per document to a Windows queue. The worker requires a compatible x64 .NET runtime (8 or later). It runs without a PDF viewer or a separate WMS installation.

### Build the package

```powershell
dotnet test tests/Printing.Tests/Printing.Tests.csproj -c Release
dotnet publish Zapqio.Runner.Module.Printing.csproj -c Release -o artifacts/publish
./tools/Test-Package.ps1 -PackagePath artifacts/module.zip
```

Run the complete suite on Windows x64. Other systems skip tests that require the Windows worker or PDFium. The deliverable is `artifacts/module.zip`. Its root marker lists only the module DLL. The `worker` folder contains the x64 process, dependencies and license notices.

</details>

Licensed under [Apache-2.0](LICENSE).

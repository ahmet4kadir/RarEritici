# RarEritici

[Türkçe](README.md) | **English**

A Windows app that deletes a RAR or ZIP archive while extracting it, so **you don't need free space for both the archive and its contents**.

Example: extracting 50 GB of files from a 50 GB archive normally needs another 50 GB of free space. RarEritici needs a few hundred MB.
If the archive is well compressed, you need roughly the difference (a 50 GB archive that unpacks to 70 GB needs about 20 GB).

The interface is available in English and Turkish. It starts in your Windows display language (English unless that is Turkish);
you can switch in the window and your choice is remembered.

<table>
  <tr>
    <td><img src="docs/en-1-light.png" alt="Start screen with the drop area"></td>
    <td><img src="docs/en-2-light.png" alt="Ready to extract"></td>
  </tr>
  <tr>
    <td><img src="docs/en-3-light.png" alt="Progress"></td>
    <td><img src="docs/en-4-light.png" alt="Result"></td>
  </tr>
</table>

<details>
<summary>Dark theme</summary>

<table>
  <tr>
    <td><img src="docs/en-1-dark.png" alt="Start screen with the drop area"></td>
    <td><img src="docs/en-2-dark.png" alt="Ready to extract"></td>
  </tr>
  <tr>
    <td><img src="docs/en-3-dark.png" alt="Progress"></td>
    <td><img src="docs/en-4-dark.png" alt="Result"></td>
  </tr>
</table>

</details>

## Usage

1. Open `RarEritici.exe` and drag a `.rar` or `.zip` file onto the window. For multi-part archives, any part will do.
2. Click **Extract and delete archive** and confirm.

Requires 64-bit Windows 10/11. Keep `UnRAR64.dll` in the same folder as `RarEritici.exe`.

### ZIP support

- Compression: stored, Deflate, Deflate64. Files larger than 4 GB (ZIP64) are supported.
- Passwords: AES-128/192/256 and legacy ZipCrypto.
- Multi-part: `.zip.001, .zip.002, …` and `.z01, .z02, …, .zip`.
- ZIPs compressed with BZip2, LZMA, Zstandard, XZ or PPMd are not supported; the app says so up front and leaves the archive untouched.

## Warnings

- **The archive is deleted permanently**; it does not go to the Recycle Bin.
- The whole archive is verified first. If it is corrupt, a part is missing, the password is wrong or there is not enough space, **nothing is deleted**.
  Because of this check, the job takes about twice as long as a normal extraction.
- If extraction is cancelled, crashes or loses power after it has started, files not yet extracted **cannot be recovered**.
  Don't use it on irreplaceable, only copies.
- If the disk fills up during extraction, the app pauses and continues by itself once space is available.
- **Pause** stops the work at any time and **Resume** picks up where it left off; the computer may sleep in between.
- Minimizing sends the app to the notification area (next to the clock), where it keeps working. Click the icon to bring the window
  back, right-click it to pause. If the job finishes there, you get a notification and the folder isn't opened.
- **Finish this file and close** saves the job once the current file is done and closes the app. When you open the app again, it checks
  the rest and continues with the next file. Available for ZIP and non-solid RAR5; the button is hidden for solid archives, encrypted
  file names and the old RAR4 format, where the remaining files couldn't be opened later. Don't move the archive or the output folder meanwhile.
- Symbolic links, NTFS permissions, alternate data streams and archive comments are not extracted. Skipped links are listed in
  `RarEritici-notes.txt` (`RarEritici-notlar.txt` in the Turkish interface) in the output folder.
- If the archive is in a OneDrive folder, OneDrive may try to sync it during the job. Extract large archives outside OneDrive.

## How it works

| Situation | How space is reclaimed |
|---|---|
| Single file, NTFS | The file is made *sparse*; disk space of the parts already read is released in 16 MB steps. The file is deleted at the end. |
| Multi-part | Each finished part is deleted immediately (the method above also applies within a part). |
| FAT32/exFAT | Sparse files are not supported: only finished parts are deleted. Single-file archives gain nothing. |
| Destination on another disk | Deleting early has no benefit; the archive is deleted only after everything succeeds. |

RAR files are read with RARLAB's official `UnRAR64.dll`. Its own extract mode is not used because it reserves the full size of the
output file up front; the app receives the data in memory and writes it itself. ZIP files are read by the app's own code: the file
list at the end is loaded into memory first, then the archive is read once from start to finish.

When a job is stopped halfway, its position is saved in `%LocalAppData%\RarEritici` (never the password). For RAR, a small record that
skips the deleted part is also written at the start of the archive, so WinRAR can open the remaining files too (7-Zip can't).

## Build and test

With the .NET SDK (8 or later):

```
dotnet build src/RarEritici.csproj -c Release
dotnet build tests/Tests.csproj -c Release
tests\bin\Release\net48\Tests.exe
```

To finish sooner, split the tests into parts and run them at the same time: `Tests.exe %TEMP% 1/4`, `Tests.exe %TEMP% 2/4`, …

The tests create real archives, so WinRAR must be installed and about 1 GB of temporary space is needed. For the ZIP tests, set the
`SEVENZIP` environment variable to the path of `7z.exe` or `7za.exe`; otherwise they are skipped. Setting `BUYUK=1` also runs the
5 GB ZIP64 test (about 11 GB of temporary space).

## Third party

`lib/UnRAR64.dll` © Alexander Roshal, distributed free of charge; see `lib/UnRAR-lisans.txt` for its terms.

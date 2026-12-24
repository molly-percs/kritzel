kritzel now also runs natively on computers with an ARM processor, such as
Snapdragon, and there is one download for every Windows 11 computer.

Download `kritzel-Setup.exe` below and run it. It looks at the processor in your
computer, fetches the version made for it and checks that it arrived unchanged.
The installer is not signed, so Windows shows a warning: click *More info*, then
*Run anyway*. The other files are the two versions themselves, their automatic
updates, and copies without installation.

- New: a version for ARM processors
- New: `kritzel-Setup.exe` picks the right version by itself
- Changed: summaries are off until you choose who writes them. Before, kritzel
  used Claude Code or another service by itself if it found one. **If you never
  chose a service, choose one in the settings to keep getting summaries.**
- New: GitHub signs a record of how the files were built, so you can check your
  download (see the README)

If you have kritzel already, it updates itself. The NPU is used on Intel
processors only.

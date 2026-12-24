Transcripts are ready sooner, above all on computers with a Snapdragon X.

Download `kritzel-Setup.exe` below and run it. It looks at the processor in your
computer, fetches the version made for it and checks that it arrived unchanged.
The installer is not signed, so Windows shows a warning: click *More info*, then
*Run anyway*. The other files are the two versions themselves, their automatic
updates, and copies without installation.

- New: kritzel can use the NPU of Snapdragon X, X Plus and X Elite. On a Surface
  Pro with a Snapdragon X Plus, four minutes of speech take 3 seconds instead of
  10, and 22 minutes take 12. **Click *Download* next to *Faster on the NPU* in the
  settings**; it is a second speech model of 1.3 GB.
- Faster: without an NPU, the processor works on two pieces of a recording at
  once if the computer has 12 GB of memory or more. That took a third off the time
  on two ARM processors and about a tenth on an Intel Xeon with four threads
- Fixed: an NPU that fails once, for example after the computer slept, is tried
  again. If it fails twice in a row, the processor takes over. Before, the
  transcript could fail

If you have kritzel already, it updates itself.

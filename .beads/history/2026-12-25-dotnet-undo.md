# 2026-12-25: Undo (MoLiM-4d2.8)

## Done
- `ChangeHistory` reads the changes from the logs, `ChangeUndoer` shows and does the undo,
  both in `Molim.Processing`. The window has "Undo..." and Ctrl+Z for the last change, and a
  dialog with the recent changes and what undoing the selected one will do. Cancel is the
  default button.
- Everything is checked first; a step that fails puts the earlier ones back. Each step is
  added to the log of the change ("undoes"), so nothing is undone twice, and an undo that
  broke off can be finished.
- New logs have the SHA-256 of each text file. Older logs stay readable: their names and
  loose files go back, their text files stay, and the dialog says so.
- MoLiM never replaces an existing text file (Analyze refuses), so there is no old content
  to keep.

## Checked, with made-up data in temporary folders
- .NET: 326 of 326 passed, 26 of them new for undo. Python: 162 passed, 1 slow test
  deselected.
- The real windows, light and dark: undo refused while a video was open, and done after.

## Not checked
- The user's own logs and folders: nothing there was read or undone.
- A network share, and pressing Ctrl+Z or clicking by hand.

## Known
- After undoing an older change, the text file that stays must be deleted by hand before the
  same title can be analyzed again.
- The commit is not pushed: that waits for the owner's answer.

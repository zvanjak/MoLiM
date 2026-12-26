# 2026-12-26: Update in Analyze (MoLiM-gus), version 1.0.2

- Analyze for one title offers Update when MoLiM's own text files are already in the folder. They are replaced through
  the change log, so a failure puts them back and Undo restores them byte for byte.
- `LibraryPlanner.ReplaceOld` decides this, only for `PlanOneAsync`; plans for many titles still report such folders.
  The hash of an old file is never saved in a plan file.
- For the same title, values that only the old file has are kept, and so is what somebody added at its end. Other lines
  would be lost, and the window says so. A file not from MoLiM, or a read-only one, still blocks.
- Fixed: neither Movie nor Series was marked in a later Analyze window, because the radio buttons shared a group name.
- Checked with made-up data only. Not checked: a real library, a real network drive, the upgrade of an installed copy.

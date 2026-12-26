# Thumbnail view of a folder (MoLiM-bxc, 1.0.5)

- `TilePanel` (Desktop) is an own virtualizing panel, because WPF has none for rows of tiles; `TileList` adds the keys.
  Both views are bound to the same items and the same selected item; only the one on the screen reports the selection.
- `TileLoader` (ViewModels) has no queue: four readers and three downloads each take what is wanted on the screen now.
  A visit number per tile tells whether it stayed. It pauses while a dialog is open that may rename folders.
- Tiles keep their old picture when the folder is read again, until they are loaded anew.
- `CoverService.FetchAsync` looks in the database once more, because a tile and the details may want the same cover.
- Found by a test that failed once in many runs: two looks of the Undo dialog could meet and call a file in use. They take turns now.
- Checked: 565 .NET tests, pictures in both themes and three sizes, keys and menu in the real window, 1,000 made-up titles.
- Not checked: a real library, a slow network drive, screens at other scales, real answers of TMDb, a screen reader.

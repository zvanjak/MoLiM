# Changelog

What is new in MoLiM's window. The version is in `dotnet/Molim.Desktop/Molim.Desktop.csproj`.

## 1.0.5 - 2026-12-26

- View: List or Thumbnail, beside "Show only those without a title". Thumbnail shows the covers side by side, with the
  genres and then the year, the length and the IMDb rating below each. The title is in the tooltip, and in the place of a
  cover that is not there. Selecting, the menu, the keys and the details are the same in both, and MoLiM remembers the choice.
- Missing covers are loaded for the thumbnails that you stop at, a few at a time, and are saved as before. Scrolling past
  loads nothing. When TMDb does not answer or the key is missing, MoLiM stops asking and says so.
- Undo could say that a file is in use when you went quickly through the list of changes. It no longer does.

## 1.0.4 - 2026-12-26

- A cover is loaded from the internet once and saved as `cover.jpg` in the folder of the movie or series. From then on
  MoLiM shows that file. Covers that MoLiM has already are written there without a download, when you select the title or
  with "Get missing covers…".
- Your own `cover.jpg` is shown and never changed. MoLiM replaces or removes only a file that it wrote and that nobody
  changed. Undo of Analyze removes it, and other renames take it along.
- Analyze used to load the cover again every time. Now it uses the one that MoLiM has.
- A cover that was looked at just while another one was saved could be loaded again. It no longer is.
- When a cover cannot be kept, MoLiM says so once.
- About… shows the logo of TMDB beside its notice, as TMDB asks.

## 1.0.3 - 2026-12-26

- Covers are kept in MoLiM's library database and shown next to the details of every movie and series, also without a
  network. Analyze, Update and Refresh data save them. For titles from before, MoLiM gets the cover the first time you
  select one, and "Get missing covers…" under Update titles gets them for a whole folder or the selected titles.
  Nothing is written in your folders, and no OMDb lookups are used.
- About… shows the version and where the data comes from, with the notice that TMDB asks for.
- An existing library database is copied to `backups` next to it before the place for covers is added.

## 1.0.2 - 2026-12-26

- When the folder already has MoLiM's text file, Analyze offers Update: it replaces the file with the fresh data and gives
  the folder its name. Before, it only complained that the file is there. The window shows what is different from the old
  file and warns when that is about another title. Undo brings the old file back exactly.
- Analyze always shows whether it looks for a movie or a series. The mark could be missing the second time it was opened.

## 1.0.1 - 2026-12-26

- A whole drive, a mapped network drive or a network share now works like any other source: Analyze, Undo and Update
  titles. Before, MoLiM only showed what is in it. The drive where Windows is installed stays protected, and folders of
  Windows and of network disks, such as the recycle bin, are not shown.
- When a drive goes away in the middle of a change, MoLiM stops and says so, and Undo finds out how far it came.
- A mapped drive and its network path count as one place, and a source is not added twice under both names.
- When Analyze is not available, its tooltip says why. That a folder with the same name is in the way is also shown on
  the right.

## 1.0.0 - 2026-12-25

The first version with a setup. It is the new MoLiM in C#; the Python version stays in the repository.

- Source folders with their movies and series. Analyze looks a title up, shows it and asks before anything changes.
- Update titles: fix prefixes, find missing IMDb ids and refresh old ratings, with a preview.
- Undo for every change, one title or a whole run.
- Statistics: ratings, decades, genres, directors, actors, sizes, and what needs fixing.
- API keys can be entered in the window. They are kept encrypted for the Windows user.
- One MoLiM for each data folder: starting it again shows the open window.

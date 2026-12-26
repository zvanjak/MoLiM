# MoLiM on .NET 10

The new version of MoLiM, in C#. The Python version in the folder above is the
reference: folder names and text files must stay the same, byte for byte.

- `Molim.Core`: folder names, the text files, and in `Lookup/` the OMDb and TMDb
  clients with their cache. No user interface, nothing that works only on Windows,
  and no code that renames, moves or deletes folders.
- `Molim.Store`: the library database and the import of the text files into it. It
  uses `molim_db/schema.sql` and follows `docs/DATABASE.md`, so both versions can
  open the same database. The import only reads the library.
- `Molim.Processing`: plans the new names of the folders in a library folder, and
  applies a plan. `LibraryPlanner` is the preview and only reads; `PlanApplier` is the
  only code that renames or moves anything in a library.
- `Molim.Reports`: the statistics, the search, their settings file and the output as a
  table, JSON or CSV. It only reads the database and lists files.
- `Molim.Cli`: the program `molim`, with the commands `movies`, `series`, `import`,
  `stats`, `search`, `unprocessed`, `prefixes`, `fix-prefixes`, `find-ids` and `refresh`.
- `Molim.ViewModels`: what the window does, without any user interface code, so that it
  can be tested.
- `Molim.Desktop`: the window (WPF, Windows only), with LiMetA's colours.
- `Molim.Screenshots`: opens the real window on a made-up library with made-up lookups and
  saves the pictures in `docs/screenshots`. With `tiles` after the folder, only those of the thumbnail view.
- `Molim.Core.Tests`: compares them with the files in `Golden/`, also under
  the Croatian and Turkish cultures. Needs no network and no API keys.
- `golden/make_golden.py`, `make_lookup_golden.py`, `make_library_golden.py`,
  `make_processing_golden.py` and `make_reports_golden.py`: make those files by calling
  the Python functions on made-up examples. They never touch a real library, the network
  or the real cache.
- `golden/check_database.py`: a test uses it to open a database made by C# with the
  Python version. The test is skipped where the repository has no `.venv`.

```powershell
dotnet test dotnet\Molim.slnx
.venv\Scripts\python dotnet\golden\make_golden.py
.venv\Scripts\python dotnet\golden\make_lookup_golden.py
.venv\Scripts\python dotnet\golden\make_library_golden.py
.venv\Scripts\python dotnet\golden\make_processing_golden.py
.venv\Scripts\python dotnet\golden\make_reports_golden.py
```

To compare many more random folder names, write to another file and test with it:

```powershell
.venv\Scripts\python dotnet\golden\make_golden.py --fuzz 20000 --seed 2 --output $env:TEMP\golden2.json
$env:MOLIM_GOLDEN = "$env:TEMP\golden2.json"; dotnet test dotnet\Molim.slnx; $env:MOLIM_GOLDEN = $null
```

The same for lookups: `make_lookup_golden.py --damaged 1500 --seed 2 --output ...`
and `MOLIM_LOOKUP_GOLDEN`; for text files `make_library_golden.py` with the same
options and `MOLIM_LIBRARY_GOLDEN`; for reports `make_reports_golden.py --titles 500
--seed 2 --output ...` and `MOLIM_REPORTS_GOLDEN`.

## The window

Run it in the MoLiM folder, where `.env` is:

```powershell
dotnet run --project dotnet\Molim.Desktop
```

Add the folders that hold movies or series, and select one to see what is in it. "Needs a
title" marks what has no proper name yet. Right-click it and choose Analyze (or F2, Enter
or a double-click): it looks the title up, shows what it found with the new name, and asks.
Only OK changes anything, and only that one title. A wrong match can be corrected there:
change the title or the year, or switch between movie and series, and look again.

When the folder already has MoLiM's text file, the button is Update: it replaces that file (for
a series also the files of its seasons) with the fresh data and gives the folder its name. The
window shows what differs from the old file, and warns when that is about another title or has
lines that would be lost. Undo brings the old files back exactly. A file that is not from MoLiM
is never replaced, and plans for many titles still only report such folders.

Undo (Ctrl+Z) puts the last change back, also after a restart: it first shows what it will
do, and the other recent changes to choose from. It deletes a text file only if it is still
as MoLiM wrote it, never overwrites anything, and changes nothing when something is in the
way. Changes from before MoLiM had Undo get their old names back too, but keep their text
files: the older logs do not say what was in them.

"View" shows the folder as a list or as thumbnails; the window remembers which. A thumbnail has the cover, the genres, and
the year, the length and the IMDb rating. They come from the text file, and from the name of the folder until that is read
or when it lacks one; what is not known is left out. Without a cover the title stands in its place. The arrow keys, Enter,
F2, Ctrl or Shift and a click, and the right-click menu work as in the list, which has the same titles in the same order.
Only what is on the screen is made and read, and at most 200 pictures stay in memory. TMDb is asked for a missing cover only
after its thumbnail was on the screen for a moment, for three at a time. After five failures in a row, or without a working
key, MoLiM stops asking until Refresh or a new key.

The details show the cover: `cover.jpg` in the title's folder, else the copy in the library database,
else the one from TMDb (never from OMDb). What comes from TMDb is saved in both places, by Analyze,
Update, Refresh data, or when the title is selected for the first time, so it is loaded once and is
there without a network too. "Get missing covers…" under Update titles does that for a folder or the
selected titles.

Your own `cover.jpg` is shown and never changed. MoLiM knows the files that it wrote by a hash in its
database, and replaces or deletes only those, and only when nobody changed them. It writes only JPEG,
and only in folders that have a name and a text file from MoLiM. When a folder cannot be written, the
copy in the database is used. Undo of Analyze removes the cover too; other renames take it along.

TMDb allows its pictures to be kept for 6 months. MoLiM renews a cover after 5 months when the title is
looked at, and deletes the copy in the database after 6. It never deletes files in the library by
itself, so the `cover.jpg` of a title that nobody looks at can stay longer.

"Update titles" changes many titles at once: all in the shown folder and its groups, or the
selected ones (Ctrl or Shift and a click, then a right-click):

- Fix prefixes: only the prefix changes, so that it fits the rating in the name.
- Find missing IMDb ids: looks up titles whose text file is missing or has no id. A result with
  another title or year is marked and not ticked; Analyze corrects it.
- Refresh data: gets the data again by IMDb id, the oldest first, for titles last saved more
  than so many months ago. A new rating changes the name too, which can be switched off.

Each shows a list first. Only what is ticked changes, after a question that names the folder and
the number, and without another lookup. A result without a rating, cast or seasons is not used,
and a text file with lines that MoLiM does not know is left alone. Lookups pause a second between
titles and can be stopped. When the daily limit of OMDb is reached (1,000 lookups for a free key)
they stop by themselves, what was found can be applied, and the next run goes on with the rest.
Undo offers the whole run as well as each title in it, and puts back the old text files exactly:
they are kept next to the log of the changes.

"Statistics" (Ctrl+2; Ctrl+1 goes back to the folders) counts the titles of all sources, or of
one source or a folder in it, for movies, series or both:

- Overview: the number of titles, the average rating, and titles by rating, decade and genre.
- Directors and Actors: ranked by the average of their best 10 titles or of all, with a
  smallest number of titles and a search by name ("durda" finds "Đurđa"). Select a person to
  see the titles.
- Sizes: the title folders and the files of 1 GB or more. Measured only when you press Measure.
- To fix: what has no title or no data, what is missing in the text files, and prefixes that
  do not fit the rating. With one source chosen, a button opens the updates below for them.

A double-click or Enter on a title opens it in Folders. "Save as CSV" saves a table as it is
shown, for Excel, but never in a source folder.

The numbers are from the last "Update from my folders" (F5), which reads all sources and
changes nothing in them. It never runs by itself. A source that is not connected keeps what is
known about it, and the screen says from when that is. After Analyze or Undo it says that the
numbers are out of date. The data is in `library.db` and `library.json` in MoLiM's own folder.

A whole drive, a mapped network drive or a share is a source like any other. The question for all its titles says that it
is for the whole drive, and how many titles that are. Only titles that MoLiM named are updated. The drive where Windows
is installed is only shown. Hidden folders, and those of Windows and of network disks, are left out.

When the drive goes away in the middle of a change, MoLiM stops there. The log marks the step as unsure, and Undo looks at
the disk to find out whether it was done. A mapped drive and its `\\server\share` are one place: they are added and counted
once, and Undo refuses when the letter belongs to another share than when the change was made. Two server names for one
computer cannot be told apart; MoLiM says so and does not guess.
Removing a source only takes it off the list. The list is in `%LOCALAPPDATA%\MoLiM\window.json`,
next to the cache and the logs of changes; `--data FOLDER` uses another folder, for a trial.
`.env` can also be in that folder.

To make the pictures again:

```powershell
dotnet run --project dotnet\Molim.Screenshots -- docs\screenshots
```

## The commands

Run them in the MoLiM folder, where `.env` is. A preview is the default:

```powershell
dotnet run --project dotnet\Molim.Cli -- movies "D:\Some folder"
dotnet run --project dotnet\Molim.Cli -- series "D:\Some folder"
dotnet run --project dotnet\Molim.Cli -- import --db "D:\molim.db" "D:\Some folder"
```

With `--apply`, `movies` and `series` look the titles up, show the plan and then do that
plan. To look at a preview first and then do exactly that, without new lookups, save it:

```powershell
dotnet run --project dotnet\Molim.Cli -- movies "D:\Some folder" --plan plan.json
dotnet run --project dotnet\Molim.Cli -- movies "D:\Some folder" --plan plan.json --apply
```

The same for many titles that have a name already:

```powershell
dotnet run --project dotnet\Molim.Cli -- fix-prefixes "D:\Some folder"
dotnet run --project dotnet\Molim.Cli -- find-ids "D:\Some folder"
dotnet run --project dotnet\Molim.Cli -- refresh "D:\Some folder" --older-than 6
```

`--help` shows everything. Exit codes: 0 all done, 1 done but something needs a look,
2 nothing was done. The cache of lookups and the logs of applies are in
`%LOCALAPPDATA%\MoLiM`, never in a library; a preview writes to that cache too.

## Statistics and search

These commands never change the library or the database. Import first, then:

```powershell
dotnet run --project dotnet\Molim.Cli -- stats ratings --db "D:\molim.db"
dotnet run --project dotnet\Molim.Cli -- stats directors --db "D:\molim.db" --settings molim.settings.json
dotnet run --project dotnet\Molim.Cli -- search --db "D:\molim.db" --actor "Uzorak" --genre Drama --min-rating 7.5 --year 1990-1999
dotnet run --project dotnet\Molim.Cli -- search --db "D:\molim.db" --format csv --out result.csv
```

| Command | Shows | Reads |
|---|---|---|
| `stats ratings` | titles by rating in each folder | database |
| `stats decades` | titles by decade | database |
| `stats genres` | titles by genre, with their average rating | database |
| `stats directors`, `stats actors` | people by the average of their best 10 titles | database |
| `stats missing` | titles without an IMDb id, rating, year, genres, cast or directors | database |
| `stats sizes` | size of each title folder, and its files of 1 GB or more | database and file sizes |
| `unprocessed` | title folders without data | the given folders |
| `prefixes` | title folders whose prefix does not fit the rating | names in the given folders |
| `search` | titles by director, actor, genre, title, rating and year | database |

`--folder`, `--group` and `--kind` narrow a report down. The settings file replaces the
lists in `myFolders.py`: copy `molim.settings.example.json` to `molim.settings.json`,
which Git ignores, and put in your own folders and names. No file is used unless
`--settings` names it. Output to a file or a pipe is UTF-8; for Excel use
`--format csv --out FILE`, which marks the file so that Excel reads the letters right.

## The log of an apply

Every change is a line of JSON in the log, written before the change starts. To undo
a run, go from the last line to the first and leave out the ids that also have a line
with `failed` or `undone`: move and rename back from `to` to `from`, and delete the
file of each `write` and the empty folder of each `create`. A `replace` has the old file in
the folder with the name of the log and `-old`: put it back under `from`.

## API keys

This is what the commands do; the window also has saved keys, see "API keys in the window" below.

`ApiKeys.Load` takes `OMDB_API_KEY` and `TMDB_API_KEY` from the environment, or
else from a `.env` file. The keys are part of the addresses that the clients call,
so never log a request address, and do not make the `HttpClient` with
`IHttpClientFactory` while its own logging is on.

## Where C# differs from Python on purpose

- A name with superscript digits as a four-digit part ("Film.²⁰¹².x") stops the
  Python version with an error. Here the part is ordinary text.
- A "year" too long for an `int` is refused as not a year.
- The latest plausible year and the "Saved on" date are passed in, not read from
  the clock.

In the lookups:

- API keys are removed from error messages and logs. The Python version puts the
  whole address, with the key, into both when the network fails.
- OMDb is called over https, not http.
- A failed lookup returns null, not an object with an empty name.
- A cached movie is not taken for a series, or the other way round.
- When a service asks for a long wait before the next attempt, C# waits a minute at
  most. The Python version waits up to six hours.
- A series without a title finds nothing, where the Python version stops with an
  error. The id "tt" finds nothing, where the Python version asks for `tt0000000`.

- A result without the data of TMDb, because TMDb could not be asked, is not kept in the
  cache. The Python version keeps it for 30 days.

In the updates (`folderReapplyUnderscoreRating`, `folderRecheckDataWithIMDB` and
`reprocessFolderIMDBData`):

- There is a preview, and undo. The Python version changes the folders at once.
- Titles in groups are included, and series are refreshed too.
- A rating below 6 without `zzz_` is a wrong prefix.
- An incomplete result never takes the place of a text file, and what somebody added after
  "Saved on" stays.
- A refresh also changes the rating and the prefix in the name, unless that is switched off.

In the import:

- Two files for the same season ("Season 1.txt" and "Season 01.txt") are reported as
  an error of that series, and the rest is imported. The Python version stops the
  whole import with a database error.
- Links to folders (symbolic links and junctions) are not followed. They are listed
  in the report, and what the database knows about folders under them stays. The
  Python version leaves out symbolic links without a word and follows junctions.
- An import that fails is rolled back at once, so nothing of it can be saved later.
- An IMDb id with digits from another script is an unrecognized id. Votes or amounts
  too large for the database are unknown.
- In old files, a Python list or dictionary with anything but texts, numbers, None,
  True and False in it (a list in a list, `\N{...}` or octal escapes) is kept as
  plain text.

In processing:

- A plan is applied as it was previewed, without new lookups. A folder that changed
  since then is left alone. The Python version looks every title up again.
- Loose videos never go into a folder that already exists; they stay loose and are
  reported. The Python version adds them to the folder.
- A folder that cannot be renamed, because the name is taken for example, is not
  touched at all. The Python version still writes the text files into it.
- A text file that already exists in an unprocessed folder is not overwritten, and the
  folder is reported.
- Characters that Windows forbids in names, which can come with a genre or an actor,
  are replaced in the folder name (`"` by `'`, `:` by ` -`, `/ \ |` by `-`; `? * < >`
  are left out) and noted in the preview. The Python version stops there with an error.
- A name longer than 255 characters is reported. A failure in one folder, such as a
  file in use, does not stop the others, and the folder is put back as it was.
- Links to other folders are reported and not processed.
- The root of a drive or of a network share can be the library: a preview first, and then `--apply` with that saved plan
  (`--plan FILE`). `--apply` alone is refused there. The drive where Windows is stays refused.
- In a root, hidden folders and the known folders of Windows and of network disks (`$RECYCLE.BIN`, `Windows`, `@eaDir`,
  `#recycle` and so on, only with exactly these names) are left out.

In the commands:

- `import` needs `--db`; the Python script takes `molim.db` in the current folder when
  none is given. A database inside an imported folder is refused.
- The lookups are cached in `%LOCALAPPDATA%\MoLiM\cache`, not in the `cache` folder of
  the project. The files have the same format.
- A preview gives exit code 1 when a title was not found or a folder cannot be renamed;
  the Python version always gives 0.

In the reports:

- They read the database, so they show the library as it was at the last import. The
  Python version reads the folders and text files each time. Only `stats sizes`,
  `unprocessed` and `prefixes` look at the disk.
- The rating and the year come from the text file, not from the folder name.
- A title in several folders counts once in `stats decades` and in the totals of
  `stats ratings`. The Python version counts every copy.
- Two movies with one name, such as a remake, are two titles for a director or an
  actor. The Python version drops the second.
- Titles with the same rating are in the order of their names, so the lists are always
  the same.
- Without names in the settings, everybody with at least three titles is compared. The
  Python version has only its lists.
- Series have no directors in their text files, so they count only for actors, as in
  the Python version.
- `search --actor` looks in the whole cast and ignores letter case. `stats actors`
  looks in the first 300 characters and minds the case, as the Python version does.
- `prefixes` reports what `folderUnderscoreStatistics` does, and also a title rated below 6
  without `zzz_`, about which the Python version says nothing.
- The import skips recycle bins. The Python version reads them.
- Decades have no limits. The Python version stops with an error from 2030, and counts
  years before 1920 in wrong decades.
- A folder that cannot be read is reported with exit code 1, and the rest is shown.

## The setup

```powershell
build\make-setup.ps1
```

runs the tests, publishes the window with .NET inside, stops if a `.env` file, a key, a database, a log or
settings are among the files (`build\check-files.ps1`), and makes `build\out\MoLiM-Setup-<version>.exe` with
Inno Setup 6. The version is `<Version>` in `dotnet/Molim.Desktop/Molim.Desktop.csproj`; raise it for each release and
write the entry in `CHANGELOG.md`. Never change `AppId` in `build\MoLiM.iss`.

The setup installs for the current Windows user, without administrator rights, by default in
`%LOCALAPPDATA%\Programs\MoLiM`. The data (source folders, library, keys, cache, logs for Undo) is in
`%LOCALAPPDATA%\MoLiM`, also for a MoLiM started with `dotnet run`. Setups and uninstalling never touch it. If MoLiM
is open, the setup asks to close it. Only one MoLiM runs for each data folder.

## API keys in the window

"API keys…" takes the OMDb and TMDb keys, tests them, and saves them encrypted for the Windows user. It can take them
from a `.env` file that you pick. For each key the window uses the saved one, then the environment variable
(`OMDB_API_KEY`, `TMDB_API_KEY`), then the `.env` file in the folder where it starts, then the one in the data folder.
The command line and the Python version use only the environment variable and `.env`.

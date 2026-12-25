"""Make the golden data for the library database: what the Python import reads and stores.

    .venv\\Scripts\\python dotnet\\golden\\make_library_golden.py

Runs molim_db on made-up files in a temporary folder and saves
  * "records": single data files and what the Python parser makes of them, as the
    text over which import_hash is computed;
  * "steps": changes of one library folder, and the report and the whole database
    after importing it each time;
  * "database": the database file after the first step, made by Python.
Paths in the library are saved relative to it. Uses no real library.
"""
import argparse
import base64
import json
import os
import random
import shutil
import sqlite3
import sys
import tempfile
from dataclasses import asdict
from pathlib import Path

import make_golden as mg  # also puts the repository on sys.path and fixes "today"

import fileOperations as fo
from molim_db import LibraryStore, import_library, text_files
from molim_db.text_files import TextFileError, read_title_file

DEFAULT_OUTPUT = mg.ROOT / "dotnet" / "Molim.Core.Tests" / "Golden" / "library.json"
TABLES = ("movies", "series", "seasons", "episodes", "people", "genres", "movie_people", "series_people",
          "movie_genres", "series_genres", "movie_box_office", "movie_files", "series_files")


def film(name="Heat", year=1995, saved_on=None, **fields):
    """The name and content of a Film data file, as MoLiM writes them."""
    return written(fo.saveTXTWithMovieData, mg.make_movie(mg.movie(name=name, imdb_name=name, year=year, **fields)), saved_on)


def show(saved_on=None, **fields):
    seasons = fields.pop("seasons", None) or mg.SERIES[3]["seasons"]
    return written(fo.saveTXTWithSeriesData, mg.make_series(mg.series(seasons, **fields)), saved_on)


def written(save, data, saved_on):
    with tempfile.TemporaryDirectory() as root:
        files = {k: v.encode() for k, v in mg.written_files(save, data, root).items()}
    if saved_on:
        files = {k: v.replace(mg.TODAY.encode(), saved_on.encode()) for k, v in files.items()}
    return files


# --------------------------------------------------------------------------- #
# Records
# --------------------------------------------------------------------------- #

OLD_FILM = """Amélie (2001)
MovieID:   0211915
Title:     Le fabuleux destin d'Amélie Poulain
Year:      2001
Released:  25 Apr 2001 (France)
Runtime:   122 min
Rating:    8.3
Votes:     780000
Genres:    Comedy, Romance, 
Directors: Jean-Pierre Jeunet
Countries: ['France', 'Germany']
Languages: ['French']
Producers: UNAVAILABLE
Writers:    Problem with writers!!! 
Box office:{'Budget': '$10,000,000 (estimated)', 'Cumulative Worldwide Gross': '$174,201,661, 18 Nov 2023'}
Cast:      Sammy Davis, Jr., Audrey Tautou
Plot:      None
Saved on:  2023-03-01"""

VALUES = {
    "MovieID": ["", "0", "None", "none", "133093", "0133093", "tt0133093", "TT12345678", "tt0", "nm0000199", "tt", "12 34"],
    "Title": ["", "None", "N/A", "Žabe: đak"],
    "Year": ["", "0", "None", "1995.7", "1,995", "-5", "nan", "inf", "0.5", "１９９５"],
    "Released": ["", "N/A", "2001-04-25", "2001-04-25T10", "2001-04-251", "5 May 2023", "15 May. 2023 (USA)", "15 September 2023",
                 "15 Svi 2023", "May 2023", "31 FEB 2001", "2001", "1 Jan 20011"],
    "Runtime": ["", "min", "0 min", "None min", "122", "122min", "1,020 min", "90.9 min", "2 h 2 min"],
    "Rating": ["", "0.0", "10.0", "10.1", "8", "7,5", "None", "-1", "1e0", "7.949999999999999"],
    "Top 250": ["7", "0", "x"],
    "Votes": ["", "0", "1,234,567", "12.5", "1e6", "None", "9007199254740993"],
    "Genres": ["", ", ,", "Drama, Drama , drama", "Sci-Fi,Drama", "N/A"],
    "Directors": ["Unavailable now", "problem with x", "A  B ,\tC", "Ana, Jr. Ivo", "X, Sr", "X, jr.", "X,Jr.,Y, Sr. , Z, Jr. Q", "[A, B]"],
    "Countries": ["['France', \"Côte d'Ivoire\"]", "['a\\'b', 'c\\\\d', 'e\\u010d', 'f\\xe9\\n', '\\q']", "[]", "['a' 'b', 'c',]", "['a', None, 1, 2.50, True]",
                  "['a'", "['a'] x", "[a]", "['a',, 'b']", "[ 'a' ,\t'b' ]", "['', ' ', 'x']", "France; Germany", "['a\\"],
    "Box office": ["", "N/A", "$1,234", "US$ 5", "€7,000,000", "£1", "INR 50,000,000", "1,000", "-$5", "$ 12,34", "$1234567, 2020", "about $5",
                   "{'Budget': 'EUR 5,000,000 (estimated)', 'Opening Weekend United States': '$36,564, 01 Jan 2001', 'Other': '$1'}",
                   "{'Gross': '$1', 'Gross World': '$2', 'Budget': 'x', 'budget': '$3', 'BUDGET': '$4'}", "{'Budget': 5}", "{'Budget' '$5'}", "{}",
                   "{'Budget': '$5'", "{'a': '$1', 'Gross': '$1', 'Gross': '$9'}"],
    "Cast": ["Žarko Žarić, Đuro Đurić, ", "千, 尋, 🎬, 千"],
    "Plot": ["", "N/A", "Unavailable", "One.\nRating:    1.0\nTitle: x\n\nLast.", "Line\u2028sep \x1c\x7f\t\"q\" \\ 🎬", "a\rb\r\nc", "x\nSaved on:  2001-01-01"],
    "Saved on": ["", "yesterday", "2020-02-30", "2020-2-3"],
}


def record_cases():
    default = "a/Folder"
    old = OLD_FILM.encode("cp1252")
    name = "Film data - Amélie (2001).txt"
    cases = [
        (default, name, {name: old}), (default, name, {name: old.replace(b"\n", b"\r\n")}),
        (default, name, {name: b"\xef\xbb\xbf" + OLD_FILM.encode()}), (default, name, {name: old + b"\x81"}),
        (default, name, {name: OLD_FILM.encode() + b"\0"}), (default, name, {name: b""}), (default, name, {name: b"nothing useful"}),
        (default, name, {name: b"\nTitle: x"}), (default, name, {name: b"x\nMovieID: 1"}),
        (default, "Film data - .txt", {"Film data - .txt": b"\nTitle: x"}),
        (default, "Film data - No year.txt", {"Film data - No year.txt": b"\nTitle: x"}),
        (default, "Film data - A (1) (2001).txt", {"Film data - A (1) (2001).txt": b"  \nTitle: x"}),
        (default, name, {name: "B (x) (1999)  \u00a0\nTitle: x".encode()}), (default, name, {name: b"(1999)\nTitle: x"}),
    ]
    lines = OLD_FILM.split("\n")
    for label, values in VALUES.items():
        for value in values:
            text = [line for line in lines if not line.startswith(label + ":")]
            order = [name.rstrip(":") for name in text_files._TITLE_LABELS]
            place = next((i for i, line in enumerate(text) if i and order.index(line.split(":")[0]) > order.index(label)), len(text))
            text.insert(place, f"{label}:".ljust(11) + value)
            cases.append((default, name, {name: "\n".join(text).encode()}))
    bare = {name: b"Am (2001)\nMovieID: 1\nYear: 0\nRating: 0.0"}
    for folder in ("__Heat  (1995) IMDB-8.3 Crime", "Heat  (1995) IMDB-10.0", "Heat (95) IMDB-8", "Heat IMDB-11.5", "Heat (0000)", "Heat  (1995, 3 seasons) IMDB-8.x"):
        cases.append((folder, name, bare))
    for values in mg.MOVIES:
        files = {k: v.encode() for k, v in mg.written_files(fo.saveTXTWithMovieData, mg.make_movie(values), ROOT[0]).items()}
        cases.append((default, *files, files))

    main = "Series data - Andor (2022).txt"
    for values in mg.SERIES:
        files = {k: v.encode() for k, v in mg.written_files(fo.saveTXTWithSeriesData, mg.make_series(values), ROOT[0]).items()}
        cases.append((default, next(k for k in files if k.startswith("Series")), files))
    files = show()
    folder = "_Andor  (2022, 9 seasons) IMDB-8.6"
    season = files["Season 1.txt"]
    cases += [
        (folder, main, files), ("Andor  (2022, 0 seasons)", main, files), ("Andor  (2022, 1 season)", main, files),
        (default, main, {main: files[main]}), (folder, main, {main: files[main]}),
        (default, main, files | {"Season 1.txt": b"broken"}), (default, main, files | {"Season 1.txt": b"\x81"}),
        (default, main, files | {"season 02.TXT": season, "Season x.txt": b"broken", "Season 3.txt.bak": b"broken"}),
        (default, main, {main: files[main], "Season 1.txt": season.replace(b"Num episodes:2", b"Num episodes:0")}),
        (default, main, {main: files[main], "Season 1.txt": b"SeasonID: 7\nNum episodes:4"}),
        (default, main, {main: files[main], "Season 1.txt": b"SeasonID: 7\n\nEpisode   : \nEpisode   : None\nAir date  : 5 May 2020\nPlot      : Year      : x\nYear      : 5"}),
    ]
    return cases


def damaged_cases(count, seed):
    """Real files with lines dropped, repeated, moved, cut or given another field's value."""
    rng = random.Random(seed)
    values = [v for group in VALUES.values() for v in group]
    name = "Film data - Amélie (2001).txt"
    shows = show()
    for number in range(count):
        series = number % 3 == 0
        files = dict(shows) if series else {name: OLD_FILM.encode()}
        target = rng.choice(list(files))
        lines = files[target].decode().split("\n")
        for _ in range(rng.randint(1, 4)):
            at = rng.randrange(len(lines))
            choice = rng.randrange(5)
            if choice == 0 and len(lines) > 1:
                del lines[at]
            elif choice == 1:
                lines.insert(rng.randrange(len(lines) + 1), lines[at])
            elif choice == 2:
                lines[at] = lines[at][:rng.randrange(len(lines[at]) + 1)]
            elif ":" in lines[at]:
                lines[at] = lines[at].split(":")[0] + ":" + rng.choice(["", " ", "   "]) + rng.choice(values)
        files[target] = "\n".join(lines).encode()
        yield (rng.choice(["a", "_X  (1995) IMDB-7.5", "X  (2001, 4 seasons) IMDB-8.0"]),
               next(k for k in files if k.startswith("Series data")) if series else name, files)


ROOT = [None]


def record(folder, name, files):
    base = Path(tempfile.mkdtemp(dir=ROOT[0])) / folder
    base.mkdir(parents=True)
    for file, content in files.items():
        (base / file).write_bytes(content)
    out = {"folder": folder, "file": name, "files": encoded(files)}
    try:
        data = json.dumps(asdict(read_title_file(base / name)), sort_keys=True, ensure_ascii=True)
        return {**out, "record": data}
    except TextFileError as exc:
        return {**out, "error": str(exc)}


def encoded(files):
    return {k: base64.b64encode(v).decode("ascii") for k, v in files.items()}


# --------------------------------------------------------------------------- #
# Steps
# --------------------------------------------------------------------------- #

def put(folder, files):
    return {f"{folder}/{name}": content for name, content in files.items()}


RONIN = dict(name="Ronin", year=1998, movieID="tt0122690")

# (what happens, files written, folders removed, folders renamed, folders imported)
STEPS = [
    ("first import", {
        **put("Al Pacino/Heat", film(votes=1, saved_on="2023-01-01")), **put("1990s/Heat", film(top250rank=110)),
        **put("1990s/Ronin", film(**RONIN)), **put("1990s/Unknown", film("Unknown", 2001, movieID=0)),
        **put("1990s/Same a", film("Same", 1999, movieID="tt7777771")), **put("1990s/Same b", film("Same", 1999, movieID="tt7777772")),
        **put("1990s/Same c", film("Same", 1999, movieID=0)),
        **put("Domaći/Čuvar šume žđć", film("Čuvar šume žđć", 1985, movieID="tt0000009", rating=7.4)),
        **put("tv/Andor", show()), "Old/Film data - Amélie (2001).txt": OLD_FILM.encode("cp1252"),
        "Old/Film data - Broken (2001).txt": b"\x00\x81", "Old/notes.txt": b"x", "Film data - Top (1990).txt": b"Top (1990)\nTitle: Top\n",
        "\U0001F3AC/Film data - Order (1990).txt": b"Order (1990)\nMovieID: 5\nVotes: 1", "\uFF21/Film data - Order (1990).txt": b"Order (1990)\nMovieID: 5\nVotes: 2",
    }, [], [], ["."]),
    ("nothing changed", {}, [], [], ["."]),
    ("overlapping folders", {}, [], [], ["1990s", ".", "1990s/Heat"]),
    ("newer data, fewer names", put("1990s/Heat", film(votes=999999, cast_complete="Žarko Žarić, ", genres="", box_office="")), [], [], ["."]),
    ("older data is kept", put("1990s/Ronin", film(**RONIN, votes=5, saved_on="2020-01-01")), [], [], ["."]),
    ("an id is found", put("1990s/Unknown", film("Unknown", 2001, movieID="tt0000077", saved_on="2020-01-01")), [], [], ["."]),
    ("an id is lost", put("1990s/Ronin", film(**{**RONIN, "movieID": 0})), [], [], ["."]),
    ("renamed", {}, [], [("1990s/Ronin", "1990s/_Ronin  (1998) IMDB-7.2")], ["."]),
    ("damaged", {"1990s/Heat/Film data - Heat (1995).txt": b"\x00", "tv/Andor/Season 1.txt": b"broken"}, [], [], ["."]),
    ("series changed", put("tv/Andor", show(seasons=[mg.season(1, mg.episode("Only"))], num_seasons=1)), [], [], ["tv"]),
    ("one folder gone, another only looks alike", put("1990s b/Heat", film()), ["1990s"], [], ["1990s b"]),
    ("everything", {}, [], [], ["."]),
    ("empty folder", {}, ["tv/Andor"], [], ["tv"]),
]


def rows_of(store, library):
    prefix = str(library) + os.sep
    out = {}
    for table in TABLES:
        rows = [dict(row) for row in store.connection.execute(f"SELECT * FROM {table} ORDER BY rowid")]
        for row in rows:
            for column in ("created_at", "updated_at"):
                row.pop(column, None)
            for column in ("data_file", "folder_path"):
                if column in row:
                    row[column] = relative(row[column], prefix)
            if row.get("rating") is not None:
                row["rating"] = str(row["rating"])
        out[table] = rows
    return out


def relative(path, prefix):
    return (path + os.sep).removeprefix(prefix).rstrip(os.sep).replace(os.sep, "/")


def steps(root):
    library, database = Path(root) / "library", Path(root) / "molim.db"
    library.mkdir()
    prefix, out, first = str(library) + os.sep, [], None
    with LibraryStore(database) as store:
        for name, files, removed, renamed, imported in STEPS:
            for file, content in files.items():
                (library / file).parent.mkdir(parents=True, exist_ok=True)
                (library / file).write_bytes(content)
            for folder in removed:
                shutil.rmtree(library / folder)
            for old, new in renamed:
                (library / old).rename(library / new)
            report = import_library(store, [library / folder for folder in imported])
            out.append({
                "name": name, "write": encoded(files), "remove": removed, "rename": [list(r) for r in renamed], "import": imported,
                "report": {
                    "files": report.files, "movies": dict(report.titles["movie"]), "series": dict(report.titles["series"]),
                    "withoutId": [relative(p, prefix) for p in report.without_id], "errors": [[relative(p, prefix), r] for p, r in report.errors],
                    "removedLocations": report.removed_locations},
                "rows": rows_of(store, library)})
            if first is None:
                first = database.read_bytes()
    return out, portable(first, library, Path(root) / "first.db")


def portable(content, library, path):
    """The database with its library at X:\\library instead of the temporary folder of this computer."""
    path.write_bytes(content)
    db = sqlite3.connect(path)
    for table in ("movie_files", "series_files"):
        db.execute(f"UPDATE {table} SET data_file = replace(data_file, ?1, ?2), folder_path = replace(folder_path, ?1, ?2)",
                   (str(library), "X:\\library"))
    for table in TABLES:
        for column in db.execute(f"SELECT name FROM pragma_table_info('{table}') WHERE name IN ('created_at', 'updated_at')").fetchall():
            db.execute(f"UPDATE {table} SET {column[0]} = '2026-12-25T12:00:00Z'")
    db.commit()
    db.execute("VACUUM")
    db.close()
    content = path.read_bytes()
    assert str(library).encode() not in content
    return base64.b64encode(content).decode("ascii")


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument("--damaged", type=int, default=60, help="records from damaged files (default 60)")
    parser.add_argument("--seed", type=int, default=1)
    options = parser.parse_args()
    if os.name != "nt":
        parser.error("run this on Windows, for the paths and line endings")
    with tempfile.TemporaryDirectory() as root:
        ROOT[0] = root
        golden = {"records": [record(*c) for c in [*record_cases(), *damaged_cases(options.damaged, options.seed)]]}
        golden["steps"], golden["database"] = steps(root)
    options.output.parent.mkdir(parents=True, exist_ok=True)
    options.output.write_text(json.dumps(golden, indent=1, ensure_ascii=True) + "\n", encoding="ascii", newline="\n")
    print(len(golden["records"]), "records,", sum("error" in r for r in golden["records"]), "refused,",
          len(golden["steps"]), "steps,", options.output.stat().st_size, "bytes")


if __name__ == "__main__":
    main()

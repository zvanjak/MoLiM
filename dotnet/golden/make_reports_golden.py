"""Make the golden data for the reports: what the Python version counts in a made-up library.

    .venv\\Scripts\\python dotnet\\golden\\make_reports_golden.py

Makes a random library in a temporary folder with MoLiM's own functions, and saves
its files and the Python statistics. MoLiM.py and myFolders.py are not used: they
hold the paths of the real library. Uses no network and no API keys.
"""
import argparse
import contextlib
import io
import json
import os
import random
import re
import tempfile
from pathlib import Path

import make_golden as mg  # also puts the repository on sys.path and fixes "today"

import fileOperations as fo
import movieStatistics
import RootFolder
import underscoreOperations

DEFAULT_OUTPUT = mg.ROOT / "dotnet" / "Molim.Core.Tests" / "Golden" / "reports.json"
FOLDERS = ["__Ana Anić", "____Drama & Žanr", "_1980's", "_Series", "Empty"]
FIRST = ["Ana", "Ivo", "Žarko", "Đurđa", "Čedo", "Mia", "Jan"]
LAST = ["Anić", "Ivić", "Žarić", "Primjer", "Coenić", "Šarić", "Uzorak"]
GENRES = ["Drama", "Comedy", "Crime", "Sci-Fi", "Action"]
PEOPLE = [f"{f} {n}" for f in FIRST for n in LAST]
NAMES = PEOPLE + ["Coen", "Ana", "Nobody Here"]


def make_library(root, rng, count):
    for folder in FOLDERS:
        (root / folder).mkdir()
    for i in range(count):
        series = i % 9 == 0
        folder = "_Series" if series else rng.choice(FOLDERS[:3])
        cast = "".join(f"{p}, " for p in rng.sample(PEOPLE, rng.choice([1, 3, 12, 40])))
        fields = dict(name=f"Naslov {i} {rng.choice(['Žaba', '(cut)', 'X'])}", year=rng.randint(1920, 2029), rating=rng.randint(10, 100) / 10,
                      genres="".join(f"{g}, " for g in rng.sample(GENRES, 2)), cast_leads="A, ", cast_complete=cast)
        directors = ", ".join(rng.sample(PEOPLE, rng.choice([1, 1, 2])))
        for place in {folder, rng.choice(FOLDERS[:3])} if i % 7 == 0 and not series else {folder}:
            (root / place / "new").mkdir()
            if series:
                fo.saveSeriesDataAndRenameFolder(mg.make_series(mg.series(movieID=f"tt{i + 1:07}", **fields)), str(root / place), "new")
            else:
                fo.saveMovieDataAndRenameFolder(mg.make_movie(mg.movie(movieID=f"tt{i + 1:07}", directors=directors, **fields)), str(root / place), "new")
    (root / FOLDERS[0] / "Not.Processed.2001").mkdir()
    (root / FOLDERS[1] / "Žaba.2002").mkdir()
    (root / FOLDERS[1] / "_No data  (2002) IMDB-7.1 Drama").mkdir()


def output_of(function, *args):
    text = io.StringIO()
    with contextlib.redirect_stdout(text):
        function(*args)
    return text.getvalue()


def wrong_prefixes():
    """Each prefix with each rating band: does folderUnderscoreStatistics report the folder?"""
    names = [f"{p}Film {r}  (2000) IMDB-{r} Drama,  CAST - A," for p in ("____", "___", "__", "_", "", "zzz_") for r in ("10.0", "9.0", "8.9", "8.0", "7.0", "6.9", "6.0", "5.9")]
    with tempfile.TemporaryDirectory() as temporary:
        for name in names:
            (Path(temporary) / name).mkdir()
        lines = output_of(underscoreOperations.folderUnderscoreStatistics, temporary).splitlines()
    return {name: any(line in (f"ERRROR -  {name}", f"ERROR - SHOULD BE HIGHER {name}") for line in lines) for name in names}


def best(titles):
    """The average of the best ten, as printDirectorsStatistics and printActorsStatistics in MoLiM.py have it."""
    titles.sort(key=lambda x: x.rating, reverse=True)
    total = 0.0
    for title in titles[0:10]:
        total += title.rating
    return {"average": total / len(titles[0:10]), "titles": len(titles)} if titles else None


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument("--titles", type=int, default=120)
    parser.add_argument("--seed", type=int, default=1)
    options = parser.parse_args()
    if os.name != "nt":
        parser.error("run this on Windows, for the names and line endings")
    with tempfile.TemporaryDirectory() as temporary:
        root = Path(temporary)
        with contextlib.redirect_stdout(io.StringIO()):
            make_library(root, random.Random(options.seed), options.titles)
            library = RootFolder.RootFolder(str(root))
            library.loadData()
        golden = {
            "directories": sorted(p.relative_to(root).as_posix() for p in root.rglob("*") if p.is_dir()),
            "files": {p.relative_to(root).as_posix(): p.read_bytes().decode("utf-8") for p in sorted(root.rglob("*.txt"))},
            "folders": {
                name: {
                    "counts": [int(n) for n in re.findall(r"\d+", output_of(movieStatistics.folderStatistics, str(root / name)).rsplit("--", 2)[-2]
                                                          + output_of(movieStatistics.folderStatistics, str(root / name)).rsplit("--", 1)[-1])],
                    "decades": [int(n) for n in re.findall(r": (\d+)", output_of(movieStatistics.printDecadesStatistics, str(root / name)))],
                } for name in FOLDERS},
            "directors": {n: best(library.getMoviesWithRatingHigherThanWithGivenDirector(5.0, n)) for n in NAMES},
            "actors": {n: best(library.getMoviesWithRatingHigherThanWithGivenActor(5.0, n)) for n in NAMES},
            "genres": {g: sorted(m.name.strip() for m in library.getMoviesWithRatingHigherThanWithGivenGenre(7.0, g)) for g in GENRES + ["Dra"]},
            "sizes": {p.relative_to(root).as_posix(): fo.getFolderSize(str(p)) for p in sorted(root.glob("*/*")) if "IMDB" in p.name},
        }
        golden["wrong_prefixes"] = wrong_prefixes()
    options.output.write_text(json.dumps(golden, indent=1, ensure_ascii=True) + "\n", encoding="ascii", newline="\n")
    print(len(golden["files"]), "files", golden["folders"][FOLDERS[1]], options.output.stat().st_size, "bytes")


if __name__ == "__main__":
    main()

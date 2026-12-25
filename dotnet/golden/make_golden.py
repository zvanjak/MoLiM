"""Make the golden data for Molim.Core.Tests from the Python version of MoLiM.

Calls the real functions in fileOperations.py on made-up examples, in a
temporary folder, and saves what they return and write. The C# tests must get
exactly the same results.

    .venv\\Scripts\\python dotnet\\golden\\make_golden.py

Run it on Windows: the files MoLiM writes there have CRLF line endings.
Uses no real library, no network and no API keys. The result does not depend
on the day it is run: "today" is fixed below.
"""
import argparse
import base64
import contextlib
import datetime
import io
import json
import os
import random
import struct
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))

import fileOperations as fo  # noqa: E402
from IMDBEpisodeData import IMDBEpisodeData  # noqa: E402
from IMDBMovieData import IMDBMovieData  # noqa: E402
from IMDBSeriesData import IMDBSeriesData  # noqa: E402
from IMDBSeriesSeasonData import IMDBSeriesSeasonData  # noqa: E402

DEFAULT_OUTPUT = ROOT / "dotnet" / "Molim.Core.Tests" / "Golden" / "golden.json"
TODAY = "2026-12-25"


class FixedDate(datetime.date):
    current = TODAY

    @classmethod
    def today(cls):
        return datetime.date.fromisoformat(cls.current)


fo.date = FixedDate


def call(function, *args):
    """{"result": ...}, or {"error": "ValueError"} when Python raises."""
    try:
        with contextlib.redirect_stdout(io.StringIO()):
            return {"result": function(*args)}
    except Exception as exc:  # the exception itself is the expected result
        return {"error": type(exc).__name__}


# --------------------------------------------------------------------------- #
# Folder names
# --------------------------------------------------------------------------- #

RELEASE_NAMES = [
    "The Accountant 2.2025", "F1 2025 1080p WEB-DL", "Sinners-2025-1080p-BluRay",
    "F1.2025. (1080p AMZN WEB-DL x265 10bit EAC3 5.1 Silence)",
    "The Accountant 2.2025 1080p_WEB-DL", "The_Third_Man_1949_720p",
    "__Leading_Underscores.1999", "Movie (1999) [1080p] {x264}", "Movie [2001]",
    # Titles that are numbers, or hold one
    "300.2006.BluRay", "1917.2019.1080p", "2012.2009.1080p", "1917", "300", "2012",
    "1917 1080p", "2001.A.Space.Odyssey.1968", "Blade.Runner.2049.2017.2160p",
    "Wonder.Woman.1984.2020.1080p", "1984.1984", "Fahrenheit 451 1966", "12.Angry.Men.1957",
    # The limits of a plausible year
    "Old.Film.1930", "Old.Film.1931", "Next.Film.2027", "Too.New.2028", "Film.0000", "Film.20255",
    "Film.1080.1999", "Film.2160.720p", "Film.19990", "Film.199",
    # Croatian and other letters
    "Tko.pjeva.zlo.ne.misli.1970.DVDRip", "Čuvar.šume.žđć.1985", "Šešir (1976)", "ĐURĐICA_1955",
    "Amélie.2001", "Das.Boot.–.Übersee.1981", "千と千尋の神隠し.2001.1080p", "Брат.1997",
    "Στέλλα 1955", "🎬.Film.2020", "Nai\u0308ve.2010",
    # Digits and spaces outside ASCII
    "Film.٢٠٠٨.x", "Film ２００８", "Film.201².1999", "Film.²⁰¹².x", "Film.𝟐𝟎𝟎𝟖.x",
    "Film\u00a02004\u2003x", "Film\u20282004", "Film\u180e2004", "Film\u200b2004", "Film\u00852004",
    "Film\x1c2004", "Film\x1f1999", "Film\t1999",
    # Series releases
    "Copenhagen.Cowboy.S01.COMPLETE.720p.NF.WEBRip.x264-GalaxyTV[TGx]",
    "The.Last.Of.Us.S01E01.1080p.WEB.H264-CAKES", "Severance.S2.2160p", "Andor Season 2 1080p",
    "Andor SEASON 2", "Andor.s1e2.x", "Some.Show.2018.S01.1080p", "Some.Show.S01.2018",
    "Show.S001", "Show.S01E123", "Show.S01E01E02", "S01.Show", "Season 1", "Season.Season",
    "Seasons.Greetings.x", "Show.S٠١.x", "1923.S01.1080p", "1883.2021.S01",
    # Nothing to find
    "House of the Dragon", "", " ", "...", "2025", "(2025)", "._-", ".2004", "Movie.txt",
    "Mission: Impossible - Fallout 2018", "Spider-Man.No.Way.Home.2021", "M.A.S.H.1970",
    "L.A. Confidential (1997)", "What's Up, Doc? 1972", "Film-1999-2000",
]

IMDB_NAMES = [
    "___Sinners  (2025) IMDB-9.1 Drama CAST - Michael B. Jordan",
    "Heat  (1995) IMDB-6.3 Crime,  CAST - Al Pacino, ", "_Heat  (1995) IMDB-7.0 ",
    "__Heat  (1995) IMDB-8.0 ", "zzz_Bad Film  (2003) IMDB-2.1 Horror,  CAST - ",
    "zzz_ _Odd_  (2003) IMDB-2.1", "zzzBad  (2003) IMDB-5.9", "zzz", "zzzz  (2003) IMDB-7.0",
    "The Accountant 2 (2025) [tt123456] 7.5",
    # Series
    "_Andor  (2022, 2 seasons) IMDB-8.6 Sci-Fi,  CAST - Diego Luna, ",
    "__Breaking Bad  (2008, 5 seasons) IMDB-9.5 Drama,  CAST - ",
    "Chernobyl  (2019, 1 seasons) IMDB-9.3 ", "Chernobyl  (2019, 1 season) IMDB-9.3 ",
    "Show  (2008,5 seasons) IMDB-7.5", "Show  (2008,  12  seasons) IMDB-7.5",
    "Show  (2008, x seasons) IMDB-7.5", "Show  (2008, 5 seasons)", "Show  (2008, 5 Seasons) IMDB-7.5",
    "(2008, 5 seasons)", " (2008, 5 seasons)",
    # Parentheses in the title
    "Film (500) Days  (2009) IMDB-7.7", "(500) Days of Summer  (2009) IMDB-7.7 Comedy",
    "Birdman (or)  (2014) IMDB-7.7", "Birdman (or)", "Film (Director's Cut) (1982)",
    "Film (1, 2 seasons)  (1999) IMDB-7.0", "1917  (2019) IMDB-8.2", "300  (2006) IMDB-7.6",
    "2012  (2009) IMDB-5.8", "Film  (1999)IMDB-7.0", "Film  (1999) x IMDB-7.0",
    # Titles that begin or end with an underscore, or use other separators
    "__Snake_Case_  (2001) IMDB-8.0", "_a.b-c_d  (2001) IMDB-7.0", "_ _  (2001) IMDB-7.0",
    # Other letters
    "_Čuvar šume žđć  (1985) IMDB-7.4", "zzz_Šešir  (1976) IMDB-5.0", "__千と千尋  (2001) IMDB-8.6",
    "🎬  (2020) IMDB-6.5", "zzz🎬🎬  (2020) IMDB-5.5", "Film  (٢٠٠٨) IMDB-7.0", "Film  (2008²) IMDB-7.0",
    # Broken names
    "", "x", "IMDB", "IMDB-", "IMDB-7.5", "No year IMDB-7.5", "Empty () IMDB-7.5", "Open (2008 IMDB-7.5",
    "Close 2008) IMDB-7.5", ")(", "a)b(2008)", "Film (2008", "🎬🎬🎬", "Film 🎬", "Film  ( 2008 ) IMDB-7.0",
    "Film  (+2008) IMDB-7.0", "Film  (2_008) IMDB-7.0", "Film  (-5) IMDB-7.0", "Film  (2008x) IMDB-7.0",
    # Ratings
    "F  (2000) IMDB-10.0 x", "F  (2000) IMDB-10", "F  (2000) IMDB-7", "F  (2000) IMDB-7,5 x",
    "F  (2000) IMDB-0.0 ", "F  (2000) IMDB-nan", "F  (2000) IMDB-inf", "F  (2000) IMDB- .5",
    "F  (2000) IMDB-1e2", "F  (2000) IMDB-1_0", "F  (2000) IMDB-٧.٥", "F  (2000) IMDB None",
]

ALPHABET = ["Heat", "2012", "1917", "300", "1999", "2008", "2030", "S01", "s2e3", "Season", "žaba", "Đ", "🎬",
            "zzz", "zzz_", "_", "__", ".", "-", " ", "  ", "(", ")", "[", "]", "(2008, 5 seasons)", "(2001)",
            " IMDB-7.5", "IMDB", "IMDB-8.", ",", "1 season", "٣", "x"]


def fuzz(count, seed):
    rng = random.Random(seed)
    return ["".join(rng.choices(ALPHABET, k=rng.randint(1, 9))) for _ in range(count)]


def release_case(name, today):
    FixedDate.current = today
    try:
        return {"input": name, "maxYear": int(today[:4]) + 1, **call(fo.getMovieNameFromFolder, name)}
    finally:
        FixedDate.current = TODAY


def saved_name_case(name):
    return {
        "input": name,
        "nameYear": call(fo.getNameYearFromNameWithIMDB, name),
        "year": call(fo.getYearFromIMDBFolderName, name),
        "rating": number(call(fo.getRatingFromIMDBFolderName, name)),
        "isSeries": fo.isSeriesFolderName(name),
    }


# --------------------------------------------------------------------------- #
# Titles
# --------------------------------------------------------------------------- #

def number(outcome):
    """A float is saved as Python prints it, so JSON cannot change it."""
    return {"result": str(outcome["result"])} if "result" in outcome else outcome


def movie(**fields):
    values = dict(
        name="Heat", imdb_name="Heat", movieID="tt0000001", year=1995, runtime=170, rating=8.3,
        votes=750123, top250rank=0, genres="Crime, Drama, ", directors="Ana Anić",
        producers="Ana Anić, Ivo Ivić", writers="Ivo Ivić", countries="Croatia, France",
        languages="Croatian, French", cast_leads="Žarko Žarić, Đuro Đurić, ",
        cast_complete="Žarko Žarić, Đuro Đurić, Čedo Čačić, ", plot="A made-up plot.",
        box_office="$67,436,818", releaseDate="15 Dec 1995")
    return {**values, **fields}


BLANK_MOVIE = dict(
    name="Nothing Known", imdb_name="", movieID=0, year=0, runtime=0, rating=0.0, votes=0, top250rank=0,
    genres="", directors="", producers="", writers="", countries="", languages="", cast_leads="",
    cast_complete="", plot="", box_office="", releaseDate="")

RATINGS = [0.0, 0.1, 1.0, 5.0, 5.9, 5.99, 6.0, 6.1, 6.9, 6.99, 7.0, 7.1, 7.5, 7.9, 7.99, 8.0, 8.1, 8.9,
           8.99, 9.0, 9.1, 9.9, 10.0]

MOVIES = [
    movie(), movie(top250rank=110), BLANK_MOVIE,
    movie(name="Čuvar šume žđć", imdb_name="Čuvar šume – žđć", plot="Šuma, žaba i „đak”. 🎬"),
    movie(name="千と千尋の神隠し", imdb_name="千と千尋の神隠し", year=2001, rating=8.6),
    movie(name="1917", imdb_name="1917", year=2019, rating=8.2), movie(name="300", year=2006, rating=7.6),
    movie(name="2012", year=2009, rating=5.8), movie(name="M.A.S.H - The_Movie", year=1970, rating=7.0),
    movie(name="Trailing space ", rating=6.0), movie(name=" Leading", rating=6.0),
    movie(name="Trailing nbsp\u00a0", rating=7.0), movie(name="_Under_", rating=9.0),
    movie(plot="First line.\nRating: poor.\n\nLast line."), movie(plot="CRLF\r\nand CR\rand LF\nend."),
    movie(plot=None), movie(plot="Tab\tand separator\u2028and nel\u0085end"),
    movie(plot="Year: in the first line\nYear:     1950\nTitle:    Another"),
    movie(plot="First line.\nYear: unknown"),
    movie(runtime="170"), movie(votes=1234567890), movie(movieID="0000001"),
]


def series(seasons=(), **fields):
    values = dict(
        name="Andor", imdb_name="Andor", movieID="tt0000002", year=2022, num_seasons=2, runtime=40, rating=8.6,
        votes=250000, writers="Ana Anić", genres="Sci-Fi, ", countries="Croatia", languages="Croatian",
        cast_leads="Žarko Žarić, ", cast_complete="Žarko Žarić, Đuro Đurić, ", plot="A made-up series.")
    return {**values, **fields, "seasons": list(seasons)}


def season(number, *episodes, **fields):
    return {"seasonID": number, "num_episodes": len(episodes), **fields, "episodes": list(episodes)}


def episode(title, **fields):
    values = dict(title=title, rating=7.9, votes=900, original_air_date="2022-09-21", year=2022, plot="Plot.")
    return {**values, **fields}


SERIES = [
    series(), series(num_seasons=1, rating=9.0), series(num_seasons=0, rating=5.9),
    series([season(1, episode("Kassa"), episode("Žabe i đaci", rating=8.0, plot="Čudo.\n\nDrugi: odlomak.")),
            season(2), season(10, episode("Late", rating=0.0, votes=0, original_air_date="", year=0, plot=""))],
           num_seasons=10),
    series([season(1, episode("None", rating=10.0, plot="a\r\nb"), num_episodes=8)], name="1923", year=2022,
           plot=None),
    series(name="Čuvari (UK)", imdb_name="Čuvari", year=2008, num_seasons=5, rating=7.0),
]


def fill(target, values):
    for key, value in values.items():
        assert hasattr(target, key), key
        setattr(target, key, value)
    return target


def make_movie(values):
    return fill(IMDBMovieData(values["name"]), values)


def make_series(values):
    data = fill(IMDBSeriesData(values["name"]), {k: v for k, v in values.items() if k != "seasons"})
    for number_, s in enumerate(values["seasons"]):
        made = fill(IMDBSeriesSeasonData(s["seasonID"]), {k: v for k, v in s.items() if k != "episodes"})
        made.episodes_list = [fill(IMDBEpisodeData(i + 1), e) for i, e in enumerate(s["episodes"])]
        data.seasons_list.append(made)
    return data


def for_json(values):
    """Ratings as text, exactly as Python prints them."""
    out = {k: (str(v) if k == "rating" else v) for k, v in values.items()}
    for key in ("seasons", "episodes"):
        if key in out:
            out[key] = [for_json(v) for v in out[key]]
    return out


def written_files(save, data, root):
    folder = Path(tempfile.mkdtemp(dir=root))
    (folder / "title").mkdir()
    save(data, str(folder), "title")
    # Bytes decoded strictly, so the text stands for exactly one byte sequence.
    return {p.name: p.read_bytes().decode("utf-8") for p in sorted((folder / "title").iterdir())}


# --------------------------------------------------------------------------- #
# Reading back
# --------------------------------------------------------------------------- #

LOADED_FIELDS = ("name", "imdb_name", "movieID", "year", "runtime", "rating", "votes", "top250rank", "genres",
                 "directors", "producers", "writers", "countries", "languages", "cast_leads", "cast_complete",
                 "plot", "box_office", "releaseDate")


def load_case(folder_name, name, year, files, root):
    folder = Path(tempfile.mkdtemp(dir=root))
    # The folder name can be one that Windows does not allow; the functions
    # only join it, so such a case is made without files.
    if files:
        (folder / folder_name).mkdir()
        for file_name, content in files.items():
            (folder / folder_name / file_name).write_bytes(content)
    args = (str(folder), folder_name, name, year)

    loaded = call(fo.loadIMDBMovieDataFromFilmData, *args)
    if "result" in loaded:
        data = loaded["result"]
        loaded["result"] = {k: getattr(data, k) for k in LOADED_FIELDS} if data.name != "" else None
        if loaded["result"] is not None:
            # An unread movieID is the number 0, a read one is text.
            loaded["result"]["movieID"] = str(data.movieID)
            loaded["result"]["runtime"] = str(data.runtime)
            loaded["result"]["rating"] = str(data.rating)
    return {
        "folder": folder_name, "name": name, "year": year,
        "files": {k: base64.b64encode(v).decode("ascii") for k, v in files.items()},
        "hasId": call(fo.doesFilmDataHasMovieID, *args),
        "id": call(fo.getMovieIDFromFilmData, *args),
        "loaded": loaded,
    }


def load_cases(root):
    cases = []
    for values in MOVIES:
        files = written_files(fo.saveTXTWithMovieData, make_movie(values), root)
        folder = fo.getMovieFolderNameFromMovieData(make_movie(values)).rstrip()
        cases.append((folder, values["name"], values["year"], {k: v.encode() for k, v in files.items()}))
    for values in SERIES:
        files = written_files(fo.saveTXTWithSeriesData, make_series(values), root)
        folder = fo.getSeriesFolderNameFromMovieData(make_series(values)).rstrip()
        cases.append((folder, values["name"], values["year"], {k: v.encode() for k, v in files.items()}))

    folder, film = "_Heat  (1995) IMDB-7.5 Crime", "Film data - Heat (1995).txt"
    head = "Heat (1995)\nMovieID:   tt0000001\n"
    texts = [
        head + "Title:     Heat\nYear:      1995\nRuntime:   170 min\nRating:    8.0\nVotes:     5\n",
        head.replace("\n", "\r"), "", "Heat (1995)", "Heat (1995)\nMovieID:", "Heat (1995)\nMovieID:tt1",
        "Heat (1995)\nTitle:     Older file without an id\nRating:    7.1\n", "MovieID:   tt1\nTitle:     x\n",
        head + "Rating:    0.0\nYear:      0\n", head + "Rating:    \n", head + "Rating:    None\n",
        head + "Rating:    7,5\n", head + "Rating:    8\n", head + "Rating:    1e1\n", head + "Year:      \n",
        head + "Year:      1_995\n", head + "Year:      １９９５\n", head + "Year:      1995.0\n",
        head + "Runtime:   170\n", head + "Runtime:   170", head + "Runtime:   None min\n", head + "Runtime:   min\n",
        head + "Runtime:   170min\n", head + "Runtime:   170 min (120 min cut)\n", head + "Runtime:\n",
        head + "Top 250:   7\n", head + "Top 250:   x\n", head + "Title:x\nGenres:    \u00a0Drama, \u2003\n",
        head + "Runtime:   🎬🎬\n", head + "  Title:     indented\n", head + "Plot:      a\u2028Title:     b\u0085c\n",
        "\ufeff" + head + "Title:     Heat\n", head + "Title:     One\nTitle:     Two\n",
    ]
    cases += [(folder, "Heat", 1995, {film: text.encode("utf-8")}) for text in texts]
    cases += [
        (folder, "Heat", 1995, {film: head.encode() + "Title:     Amélie\n".encode("cp1252")}),
        (folder, " Heat ", 1995, {film: head.encode()}),
        (folder, "Heat", 1996, {film: head.encode()}),
        ("Heat", "Heat", 1995, {film: head.encode()}),
        ("Heat", "Heat", 1995, {film: (head + "Rating:    7.0\n").encode()}),
        ("Heat", "Heat", 1995, {}),
        # A series folder is looked up as "Series data - ...", never as a film.
        ("Heat  (1995, 1 seasons) IMDB-7.5", "Heat", 1995, {film: head.encode()}),
    ]
    return [load_case(*case, root) for case in cases]


# --------------------------------------------------------------------------- #
# Numbers
# --------------------------------------------------------------------------- #

FLOATS = [0.0, -0.0, 1.0, 7.0, 7.5, 8.0, 10.0, 100.0, 0.1, 0.1 + 0.2, 1 / 3, 7.949999999999999, 1e15, 1e16, 1.5e16,
          123456789012345680.0, 9999999999999998.0, 1e22, 1e100, 0.001, 0.0001, 0.00012, 0.00001, 1.5e-7,
          5e-324, 1.7976931348623157e308, -7.5, -1e-5, float("inf"), float("-inf"), float("nan")]


def main():
    parser = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument("--fuzz", type=int, default=250, help="random folder names (default 250)")
    parser.add_argument("--seed", type=int, default=1)
    options = parser.parse_args()
    if os.name != "nt":
        parser.error("run this on Windows, for the line endings")

    random_names = fuzz(options.fuzz, options.seed)
    with tempfile.TemporaryDirectory() as root:
        golden = {
            "savedOn": TODAY,
            "releaseNames": [release_case(n, TODAY) for n in RELEASE_NAMES + IMDB_NAMES + random_names]
            + [release_case(n, "2008-01-01") for n in ("Film.2009", "Film.2010", "Film.2010.2007")],
            "savedNames": [saved_name_case(n) for n in IMDB_NAMES + RELEASE_NAMES + random_names],
            "movies": [
                {"movie": for_json(m), "folder": fo.getMovieFolderNameFromMovieData(make_movie(m)),
                 "files": written_files(fo.saveTXTWithMovieData, make_movie(m), root)}
                for m in MOVIES + [movie(rating=r) for r in RATINGS]],
            "series": [
                {"series": for_json(s), "folder": fo.getSeriesFolderNameFromMovieData(make_series(s)),
                 "files": written_files(fo.saveTXTWithSeriesData, make_series(s), root)}
                for s in SERIES + [series(rating=r) for r in RATINGS]],
            "loads": load_cases(root),
            "floats": [{"bits": str(struct.unpack("<q", struct.pack("<d", f))[0]), "text": str(f)} for f in FLOATS],
        }
    options.output.parent.mkdir(parents=True, exist_ok=True)
    options.output.write_text(json.dumps(golden, indent=1, ensure_ascii=True) + "\n", encoding="ascii", newline="\n")
    print({k: len(v) for k, v in golden.items() if isinstance(v, list)}, options.output.stat().st_size, "bytes")


if __name__ == "__main__":
    main()

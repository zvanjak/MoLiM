"""Tests for the SQLite library: text file parsing, import, and safety.

All libraries are built in temporary folders. Most files are produced by the
real writers in fileOperations, so a change of format there shows up here.
"""
import importlib.util
import os
import shutil
import sqlite3
from pathlib import Path

import pytest

import fileOperations
from IMDBEpisodeData import IMDBEpisodeData
from IMDBMovieData import IMDBMovieData
from IMDBSeriesData import IMDBSeriesData
from IMDBSeriesSeasonData import IMDBSeriesSeasonData
from molim_db import LibraryStore, StoreError, import_library
from molim_db import text_files
from molim_db.text_files import TextFileError, normalize_imdb_id, read_title_file


# --------------------------------------------------------------------------- #
# Helpers
# --------------------------------------------------------------------------- #


def movie(name="Heat", year=1995, movie_id="tt0113277", **fields):
    data = IMDBMovieData(name)
    values = dict(
        imdb_name=name, movieID=movie_id, year=year, runtime=170, rating=8.3,
        votes=750123, genres="Crime, Drama, ", directors="Michael Mann",
        producers="Art Linson, Michael Mann", writers="Michael Mann",
        countries="United States", languages="English, Spanish",
        cast_complete="Al Pacino, Robert De Niro, Val Kilmer, ",
        plot="A group of professional bank robbers.",
        box_office="$67,436,818", releaseDate="15 Dec 1995")
    for key, value in {**values, **fields}.items():
        setattr(data, key, value)
    return data


def episode(number, title, plot="", **fields):
    data = IMDBEpisodeData(number)
    data.title, data.plot = title, plot
    for key, value in fields.items():
        setattr(data, key, value)
    return data


def series():
    data = IMDBSeriesData("Andor")
    data.imdb_name, data.movieID, data.year = "Andor", "tt9253284", 2022
    data.rating, data.votes, data.runtime = 8.6, 250000, 40
    data.genres, data.writers = "Sci-Fi, ", "Tony Gilroy"
    data.cast_complete, data.plot = "Diego Luna, ", "Prequel to Rogue One."
    for number, episodes in (
        (1, [episode(1, "Kassa", "First.\n\nSecond: paragraph.", rating=7.9, votes=900,
                     year=2022, original_air_date="2022-09-21"),
             episode(2, "That Would Be Me")]),
        (10, [episode(1, "Late")]),
    ):
        season = IMDBSeriesSeasonData(number)
        season.num_episodes, season.episodes_list = len(episodes), episodes
        data.seasons_list.append(season)
    return data


def write(root, folder, data):
    """Save *data* with MoLiM's own writer and return the data file.

    The writers join paths with a backslash. Outside Windows that gives one
    oddly named file per path, which is moved to where Windows would put it.
    """
    target = root / folder
    target.mkdir(parents=True, exist_ok=True)
    is_movie = isinstance(data, IMDBMovieData)
    save = (fileOperations.saveTXTWithMovieData if is_movie
            else fileOperations.saveTXTWithSeriesData)
    save(data, str(target.parent), target.name)
    for stray in target.parent.parent.iterdir():
        if "\\" in stray.name:
            shutil.move(stray, target / stray.name.split("\\")[-1])
    prefix = "Film data - " if is_movie else "Series data - "
    return target / f"{prefix}{data.name} ({data.year}).txt"


def set_saved_on(path, day):
    lines = path.read_text(encoding="utf-8").split("\n")
    lines[-1] = f"Saved on:  {day}"
    path.write_text("\n".join(lines), encoding="utf-8")


def snapshot(root):
    return {
        str(p.relative_to(root)): (p.stat().st_mtime_ns, p.read_bytes() if p.is_file() else None)
        for p in [root, *root.rglob("*")]
    }


@pytest.fixture
def library(tmp_path):
    root = tmp_path / "library"
    root.mkdir()
    return root


@pytest.fixture
def store():
    with LibraryStore(":memory:") as opened:
        yield opened


def rows(store, sql, *params):
    return [tuple(row) for row in store.connection.execute(sql, params)]


def dump(store):
    return list(store.connection.iterdump())


# --------------------------------------------------------------------------- #
# Parsing
# --------------------------------------------------------------------------- #


@pytest.mark.unit
class TestParsing:
    def test_movie_written_by_molim(self, library):
        record = read_title_file(write(library, "dir/Heat", movie(top250rank=110)))
        assert (record.kind, record.name, record.imdb_name) == ("movie", "Heat", "Heat")
        assert record.imdb_id == "tt0113277"
        assert (record.year, record.runtime_min, record.rating) == (1995, 170, 8.3)
        assert (record.votes, record.top250_rank) == (750123, 110)
        assert record.release_date == "1995-12-15"
        assert record.release_date_text == "15 Dec 1995"
        assert record.box_office == {"gross_domestic": (67436818, "USD")}
        assert record.genres == ["Crime", "Drama"]
        assert record.people["actor"] == ["Al Pacino", "Robert De Niro", "Val Kilmer"]
        assert record.people["producer"] == ["Art Linson", "Michael Mann"]
        assert record.countries == "United States"
        assert record.languages == "English, Spanish"
        assert record.saved_on is not None

    def test_series_with_seasons(self, library):
        folder = "tv/_Andor  (2022, 2 seasons) IMDB-8.6 Sci-Fi"
        record = read_title_file(write(library, folder, series()))
        assert (record.kind, record.imdb_id, record.num_seasons) == ("series", "tt9253284", 2)
        assert [s.season_number for s in record.seasons] == [1, 10]
        first, second = record.seasons[0].episodes
        assert (first.title, first.rating, first.votes) == ("Kassa", 7.9, 900)
        assert first.air_date == "2022-09-21"
        assert first.plot == "First.\n\nSecond: paragraph."
        assert (second.episode_number, second.title) == (2, "That Would Be Me")
        assert (second.rating, second.votes, second.plot) == (None, None, None)

    def test_cinemagoer_era_file(self, library):
        path = library / "Film data - Amélie (2001).txt"
        path.write_bytes("\r\n".join([
            "Amélie (2001)",
            "MovieID:   0211915",
            "Title:     Le fabuleux destin d'Amélie Poulain",
            "Year:      2001",
            "Released:  25 Apr 2001 (France)",
            "Runtime:   122 min",
            "Rating:    8.3",
            "Votes:     780000",
            "Genres:    Comedy, Romance, ",
            "Directors: Jean-Pierre Jeunet",
            "Countries: ['France', 'Germany']",
            "Languages: ['French']",
            "Producers: UNAVAILABLE",
            "Writers:    Problem with writers!!! ",
            "Box office:{'Budget': '$10,000,000 (estimated)', "
            "'Cumulative Worldwide Gross': '$174,201,661, 18 Nov 2023'}",
            "Cast:      Sammy Davis, Jr., Audrey Tautou",
            "Plot:      None",
            "Saved on:  2023-03-01",
        ]).encode("cp1252"))
        record = read_title_file(path)
        assert record.name == "Amélie"
        assert record.imdb_id == "tt0211915"
        assert record.release_date == "2001-04-25"
        assert record.box_office == {
            "budget": (10000000, "USD"), "gross_worldwide": (174201661, "USD")}
        assert (record.countries, record.languages) == ("France, Germany", "French")
        assert record.people["producer"] == record.people["writer"] == []
        assert record.people["actor"] == ["Sammy Davis, Jr.", "Audrey Tautou"]
        assert record.plot is None
        assert record.saved_on == "2023-03-01"

    def test_plot_over_several_lines_is_not_read_as_fields(self, library):
        plot = "First line.\nRating: poor, said the critics.\n\nLast line."
        record = read_title_file(write(library, "a/Heat", movie(plot=plot)))
        assert record.plot == plot
        assert record.rating == 8.3
        assert record.saved_on is not None

    def test_unknown_values_become_none(self, library):
        record = read_title_file(write(library, "a/Heat", movie(
            movie_id=0, runtime=0, rating=0.0, votes=0, box_office="", plot=None,
            releaseDate="")))
        assert record.imdb_id is None
        assert (record.runtime_min, record.rating, record.votes) == (None, None, None)
        assert (record.box_office_text, record.box_office, record.plot) == (None, {}, None)

    def test_rating_and_year_fall_back_to_folder_name(self, library):
        folder = "a/__Heat  (1995) IMDB-8.3 Crime"
        record = read_title_file(write(library, folder, movie(year=0, rating=0.0)))
        assert (record.year, record.rating) == (1995, 8.3)

    @pytest.mark.parametrize("raw, expected", [
        ("133093", "tt0133093"), ("0133093", "tt0133093"), ("tt0133093", "tt0133093"),
        ("tt12345678", "tt12345678"), ("0", None), ("", None), ("None", None),
    ])
    def test_normalize_imdb_id(self, raw, expected):
        assert normalize_imdb_id(raw) == expected

    def test_garbage_is_rejected(self, library):
        path = library / "Film data - X (2000).txt"
        path.write_text("nothing useful", encoding="utf-8")
        with pytest.raises(TextFileError):
            read_title_file(path)
        with pytest.raises(TextFileError):
            normalize_imdb_id("nm0000199")


# --------------------------------------------------------------------------- #
# Import
# --------------------------------------------------------------------------- #


@pytest.mark.integration
class TestImport:
    def test_stores_movie_and_series(self, library, store):
        write(library, "crime/Heat", movie())
        write(library, "tv/Andor", series())
        report = import_library(store, [library])
        assert (report.files, report.errors) == (2, [])
        assert rows(store, "SELECT imdb_id, votes, box_office_text FROM movies") == [
            ("tt0113277", 750123, "$67,436,818")]
        assert rows(store, "SELECT kind, amount, currency FROM movie_box_office") == [
            ("gross_domestic", 67436818, "USD")]
        assert rows(store, """
            SELECT p.name FROM people p JOIN movie_people mp ON mp.person_id = p.id
            WHERE mp.role = 'actor' ORDER BY mp.position""") == [
                ("Al Pacino",), ("Robert De Niro",), ("Val Kilmer",)]
        assert rows(store, """
            SELECT s.season_number, e.episode_number, e.title FROM episodes e
            JOIN seasons s ON s.id = e.season_id ORDER BY 1, 2""") == [
                (1, 1, "Kassa"), (1, 2, "That Would Be Me"), (10, 1, "Late")]
        assert rows(store, "PRAGMA foreign_key_check") == []

    def test_repeated_import_changes_nothing(self, library, store):
        write(library, "crime/Heat", movie())
        write(library, "crime/Unknown", movie("Unknown", 2001, 0))
        write(library, "tv/Andor", series())
        import_library(store, [library])
        before = dump(store)
        report = import_library(store, [library])
        assert report.titles["movie"] == {"unchanged": 2}
        assert report.titles["series"] == {"unchanged": 1}
        assert dump(store) == before

    def test_same_movie_in_two_folders_is_one_movie(self, library, store):
        old = write(library, "Al Pacino/Heat", movie(votes=1))
        write(library, "1990s/Heat", movie(votes=2))
        set_saved_on(old, "2023-01-01")
        import_library(store, [library])
        assert rows(store, "SELECT votes FROM movies") == [(2,)]
        assert rows(store, "SELECT count(*) FROM movie_files") == [(2,)]
        before = dump(store)
        import_library(store, [library])
        assert dump(store) == before

    def test_newer_file_updates_and_older_does_not(self, library, store):
        path = write(library, "a/Heat", movie())
        set_saved_on(path, "2024-01-01")
        import_library(store, [library])

        write(library, "a/Heat", movie(votes=999999, cast_complete="Al Pacino, "))
        assert import_library(store, [library]).titles["movie"] == {"updated": 1}
        assert rows(store, "SELECT votes FROM movies") == [(999999,)]
        assert rows(store, "SELECT count(*) FROM people WHERE name = 'Val Kilmer'") == [(0,)]

        write(library, "a/Heat", movie(votes=5))
        set_saved_on(path, "2020-01-01")
        assert import_library(store, [library]).titles["movie"] == {"kept": 1}
        assert rows(store, "SELECT votes FROM movies") == [(999999,)]

    def test_renamed_folder_updates_location(self, library, store):
        path = write(library, "a/Heat", movie())
        write(library, "a/Ronin", movie("Ronin", 1998, "tt0122690"))
        import_library(store, [library])
        path.parent.rename(library / "a" / "__Heat  (1995) IMDB-8.3")
        report = import_library(store, [library])
        assert report.removed_locations == 1
        assert rows(store, "SELECT count(*) FROM movies") == [(2,)]
        assert sorted(Path(f).name for f, in rows(store, "SELECT folder_path FROM movie_files")) == [
            "Ronin", "__Heat  (1995) IMDB-8.3"]

    def test_empty_root_does_not_forget_locations(self, library, store):
        write(library, "a/Heat", movie())
        import_library(store, [library])
        shutil.rmtree(library / "a")
        import_library(store, [library])
        assert rows(store, "SELECT count(*) FROM movie_files") == [(1,)]

    def test_other_roots_are_left_alone(self, library, store):
        write(library, "a/Heat", movie())
        write(library, "ab/Ronin", movie("Ronin", 1998, "tt0122690"))
        import_library(store, [library])
        import_library(store, [library / "a"])
        assert rows(store, "SELECT count(*) FROM movie_files") == [(2,)]

    def test_movie_that_gets_an_id_later_is_not_duplicated(self, library, store):
        write(library, "a/Heat", movie(movie_id=0))
        assert len(import_library(store, [library]).without_id) == 1
        write(library, "a/Heat", movie())
        import_library(store, [library])
        assert rows(store, "SELECT imdb_id FROM movies") == [("tt0113277",)]

    def test_copy_without_id_joins_the_movie_with_id(self, library, store):
        write(library, "a/Heat", movie(movie_id=0, votes=1))
        write(library, "b/Heat", movie())
        import_library(store, [library])
        assert rows(store, "SELECT imdb_id, votes FROM movies") == [("tt0113277", 750123)]
        assert rows(store, "SELECT count(*) FROM movie_files") == [(2,)]

    def test_same_name_and_year_with_different_ids_stay_apart(self, library, store):
        write(library, "a/Heat", movie())
        write(library, "b/Heat", movie(movie_id="tt7777777"))
        write(library, "c/Heat", movie(movie_id=0))
        import_library(store, [library])
        import_library(store, [library])
        assert rows(store, "SELECT count(*) FROM movies") == [(3,)]

    def test_bad_file_is_reported_and_the_rest_imported(self, library, store):
        path = write(library, "a/Heat", movie())
        write(library, "a/Ronin", movie("Ronin", 1998, "tt0122690"))
        import_library(store, [library])
        path.write_bytes(b"\x00\x81\xff")
        report = import_library(store, [library])
        assert [p for p, _ in report.errors] == [str(path)]
        assert report.titles["movie"] == {"unchanged": 1}
        # What was known about the broken file is still there.
        assert rows(store, "SELECT count(*) FROM movies") == [(2,)]
        assert rows(store, "SELECT count(*) FROM movie_files") == [(2,)]

    def test_bad_season_file_keeps_the_stored_series(self, library, store):
        write(library, "tv/Andor", series())
        import_library(store, [library])
        (library / "tv/Andor/Season 1.txt").write_text("broken", encoding="utf-8")
        assert len(import_library(store, [library]).errors) == 1
        assert rows(store, "SELECT count(*) FROM episodes") == [(3,)]

    def test_library_folder_is_not_changed(self, library, store):
        write(library, "a/Heat.1995.1080p", movie())
        write(library, "tv/Andor", series())
        (library / "a/loose.mkv").write_bytes(b"video")
        before = snapshot(library)
        import_library(store, [library])
        import_library(store, [library])
        assert snapshot(library) == before

    def test_library_files_are_opened_read_only(self, library, store, monkeypatch):
        write(library, "tv/Andor", series())

        def forbidden(*args, **kwargs):
            raise AssertionError("the import tried to change the library")

        for name in ("rename", "replace", "remove", "unlink", "rmdir", "mkdir", "utime"):
            monkeypatch.setattr(os, name, forbidden)
        for name in ("write_text", "write_bytes", "touch", "rename", "replace", "unlink"):
            monkeypatch.setattr(text_files.Path, name, forbidden)
        assert import_library(store, [library]).errors == []


# --------------------------------------------------------------------------- #
# Database file and command line
# --------------------------------------------------------------------------- #


@pytest.mark.integration
class TestDatabaseFile:
    def test_refuses_other_databases(self, tmp_path):
        path = tmp_path / "other.db"
        other = sqlite3.connect(path)
        other.execute("CREATE TABLE notes (x)")
        other.close()
        before = path.read_bytes()
        with pytest.raises(StoreError, match="not a MoLiM library"):
            LibraryStore(path)
        assert path.read_bytes() == before

    def test_refuses_files_that_are_not_databases(self, tmp_path):
        path = tmp_path / "Film data - Heat (1995).txt"
        path.write_text("Heat (1995)\n" * 100, encoding="utf-8")
        before = path.read_bytes()
        with pytest.raises(StoreError):
            LibraryStore(path)
        assert path.read_bytes() == before

    def test_refuses_newer_schema(self, tmp_path):
        path = tmp_path / "molim.db"
        with LibraryStore(path) as store:
            store.connection.execute("PRAGMA user_version = 99")
        with pytest.raises(StoreError, match="schema version 99"):
            LibraryStore(path)


@pytest.mark.integration
class TestCommandLine:
    @pytest.fixture
    def main(self):
        script = Path(__file__).parent.parent / "scripts" / "migrate_to_db.py"
        spec = importlib.util.spec_from_file_location("migrate_to_db", script)
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        return module.main

    def test_import_twice(self, main, library, tmp_path, capsys):
        write(library, "a/Heat", movie())
        db = tmp_path / "molim.db"
        assert main(["--db", str(db), str(library)]) == 0
        assert "Movies: 1 added" in capsys.readouterr().out
        assert main(["--db", str(db), str(library)]) == 0
        assert "Movies: 0 added, 0 updated, 1 unchanged" in capsys.readouterr().out

    def test_missing_folder_creates_no_database(self, main, tmp_path):
        db = tmp_path / "molim.db"
        assert main(["--db", str(db), str(tmp_path / "nowhere")]) == 2
        assert not db.exists()

    def test_exit_code_reports_bad_files(self, main, library, tmp_path):
        (library / "Film data - X (2000).txt").write_text("junk", encoding="utf-8")
        assert main(["--db", str(tmp_path / "molim.db"), str(library)]) == 1

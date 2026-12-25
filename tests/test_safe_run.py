"""
Tests for running MoLiM safely: the command line, the rename preview, and the
functions that rename folders. Everything runs in temporary folders with the
movie lookups replaced by fixed data.
"""
import os
from pathlib import Path

import pytest

import config
import fileOperations
import FolderWithMovies
import MoLiM
import movieStatistics
import myFolders
import processing
import underscoreOperations
from IMDBMovieData import IMDBMovieData
from IMDBSeriesData import IMDBSeriesData
from molim_data import movie_data_service

MATRIX_FOLDER = "__The Matrix  (1999) IMDB-8.7 Action CAST - Keanu Reeves"
SERIES_FOLDER = "___Breaking Bad  (2008, 5 seasons) IMDB-9.5 Crime CAST - Bryan Cranston"


def make_movie(name="The Matrix"):
    movie = IMDBMovieData(name)
    movie.year = 1999
    movie.rating = 8.7
    movie.genres = "Action"
    movie.cast_leads = "Keanu Reeves"
    movie.directors = "Lana Wachowski"
    movie.movieID = "tt0133093"
    return movie


def make_series(name="Breaking Bad"):
    series = IMDBSeriesData(name)
    series.year = 2008
    series.num_seasons = 5
    series.rating = 9.5
    series.genres = "Crime"
    series.cast_leads = "Bryan Cranston"
    series.movieID = "tt0903747"
    return series


def snapshot(folder):
    """Every path below folder, with its modification time and content."""
    return {
        str(p.relative_to(folder)): (p.stat().st_mtime_ns, p.read_bytes() if p.is_file() else None)
        for p in Path(folder).rglob("*")
    }


@pytest.fixture
def lookups(mocker):
    """Replace the API lookups and pretend the keys are set."""
    mocker.patch("config.get_settings", return_value=config.Settings("omdb", "tmdb"))
    movies = mocker.patch("imdbAccess.fetchMovieData", side_effect=lambda name, year: make_movie(name))
    series = mocker.patch("imdbAccess.fetchSeriesData", side_effect=lambda name: make_series(name))
    return movies, series


@pytest.fixture
def movies_folder(tmp_path):
    folder = tmp_path / "Movies"
    (folder / "The.Matrix.1999.1080p").mkdir(parents=True)
    (folder / "The.Matrix.1999.1080p" / "matrix.mkv").write_bytes(b"v")
    (folder / "Heat.1995.mkv").write_bytes(b"v")
    (folder / "Heat.1995.srt").write_bytes(b"s")
    return folder


class TestCommandLine:

    def test_folder_is_required(self):
        with pytest.raises(SystemExit):
            MoLiM.main([])
        with pytest.raises(SystemExit):
            MoLiM.main(["movies"])

    def test_missing_folder_is_refused(self, tmp_path, lookups):
        with pytest.raises(SystemExit):
            MoLiM.main(["movies", str(tmp_path / "nope")])

    @pytest.mark.parametrize("extra", [[], ["--apply"]])
    def test_drive_root_is_refused(self, lookups, mocker, capsys, extra):
        process = mocker.patch("processing.processSeriesFolder")
        with pytest.raises(SystemExit):
            MoLiM.main(["series", os.path.abspath(os.sep)] + extra)
        assert "root of a drive" in capsys.readouterr().err
        process.assert_not_called()

    def test_missing_api_keys_stop_before_any_change(self, movies_folder, mocker):
        mocker.patch("config.get_settings", return_value=config.Settings("", ""))
        before = snapshot(movies_folder)
        assert MoLiM.main(["movies", str(movies_folder), "--apply"]) == 2
        assert snapshot(movies_folder) == before


class TestPreview:

    def test_movies_preview_changes_nothing(self, movies_folder, lookups, capsys):
        before = snapshot(movies_folder)
        assert MoLiM.main(["movies", str(movies_folder)]) == 0
        assert snapshot(movies_folder) == before

        out = capsys.readouterr().out
        assert "TO:    " + MATRIX_FOLDER in out
        # The loose file is previewed too, as the folder it would get.
        assert "WOULD MOVE: Heat.1995.mkv -> Heat.1995/" in out
        assert "TO:    __Heat  (1999) IMDB-8.7" in out
        assert "2 folder(s) would be renamed" in out

    def test_series_preview_changes_nothing(self, tmp_path, lookups, capsys):
        (tmp_path / "Breaking.Bad.S01").mkdir()
        before = snapshot(tmp_path)
        assert MoLiM.main(["series", str(tmp_path)]) == 0
        assert snapshot(tmp_path) == before
        assert "TO:    " + SERIES_FOLDER in capsys.readouterr().out

    def test_preview_matches_what_apply_does(self, movies_folder, lookups):
        planned = processing.processFolder(str(movies_folder), dry_run=True)
        assert MoLiM.main(["movies", str(movies_folder), "--apply"]) == 0
        assert sorted(planned) == sorted(p.name for p in movies_folder.iterdir())
        assert (movies_folder / MATRIX_FOLDER / "matrix.mkv").is_file()
        assert (movies_folder / MATRIX_FOLDER / "Film data - The Matrix (1999).txt").is_file()

    def test_two_folders_with_the_same_new_name(self, tmp_path, lookups, capsys):
        (tmp_path / "The.Matrix.1999.1080p").mkdir()
        (tmp_path / "The.Matrix.1999.720p").mkdir()
        assert processing.processFolder(str(tmp_path), dry_run=True) == [MATRIX_FOLDER]
        assert "WOULD NOT RENAME" in capsys.readouterr().out

    def test_lookup_cache_is_not_in_the_working_directory(self):
        project = Path(MoLiM.__file__).resolve().parent
        assert movie_data_service.DEFAULT_CACHE_DIR == project / "cache"


class TestSeriesYear:

    @pytest.mark.parametrize("folder, name, year", [
        (SERIES_FOLDER, "Breaking Bad", "2008"),
        ("_Solo  (2020, 1 seasons) IMDB-7.0 Drama CAST - X", "Solo", "2020"),
        (MATRIX_FOLDER, "The Matrix", "1999"),
        ("_Birdman or (The Virtue)  (2014) IMDB-7.7 Drama CAST - X", "Birdman or (The Virtue)", "2014"),
    ])
    def test_name_and_year(self, folder, name, year):
        parsed_name, parsed_year = fileOperations.getNameYearFromNameWithIMDB(folder)
        assert (parsed_name.strip(), parsed_year) == (name, year)
        assert fileOperations.getYearFromIMDBFolderName(folder) == int(year)

    @pytest.fixture
    def processed(self, tmp_path):
        """A root with one folder holding a processed movie and series."""
        folder = tmp_path / "root" / "Mixed"
        (folder / "a").mkdir(parents=True)
        (folder / "b").mkdir()
        fileOperations.saveMovieDataAndRenameFolder(make_movie(), str(folder), "a")
        fileOperations.saveSeriesDataAndRenameFolder(make_series(), str(folder), "b")
        assert {p.name for p in folder.iterdir()} == {MATRIX_FOLDER, SERIES_FOLDER}
        return folder

    def test_folder_statistics(self, processed, capsys):
        movieStatistics.folderStatistics(str(processed))
        # One 9+, one 8+, nothing unprocessed, nothing without a movie ID.
        assert "  1,   1,   0,   0,   0   --  0,  0" in capsys.readouterr().out

    def test_decades_statistics(self, processed, capsys):
        movieStatistics.printDecadesStatistics(str(processed))
        movieStatistics.printRootDecadesStatistics(str(processed.parent))
        out = capsys.readouterr().out
        assert out.count("Decade 1990 - 2000 : 1") == 2
        assert out.count("Decade 2000 - 2010 : 1") == 2

    def test_load_data_includes_series(self, processed):
        folder = FolderWithMovies.FolderWithMovies(str(processed))
        folder.loadData()
        assert sorted((m.name.strip(), m.year) for m in folder.movies) == [("Breaking Bad", 2008), ("The Matrix", 1999)]

    def test_recheck_leaves_series_alone(self, processed, lookups):
        before = snapshot(processed)
        processing.folderRecheckDataWithIMDB(str(processed))
        assert snapshot(processed) == before
        lookups[0].assert_not_called()

    def test_copy_directors_lists_movies(self, processed, mocker, capsys):
        mocker.patch.object(myFolders, "getMiscDirectorsList", return_value=["Lana Wachowski"])
        before = snapshot(processed)
        processing.copyDirectors([str(processed)])
        out = capsys.readouterr().out
        assert "Lana Wachowski" in out and "The Matrix  (1999)" in out
        assert snapshot(processed) == before


class TestUnderscoreRenames:

    @pytest.mark.parametrize("old, new", [
        ("_A  (2000) IMDB-9.1 X", "___A  (2000) IMDB-9.1 X"),
        ("___A  (2000) IMDB-8.1 X", "__A  (2000) IMDB-8.1 X"),
        ("A  (2000) IMDB-7.1 X", "_A  (2000) IMDB-7.1 X"),
        ("zzz_A  (2000) IMDB-6.1 X", "A  (2000) IMDB-6.1 X"),
        ("_A  (2000) IMDB-5.1 X", "zzz_A  (2000) IMDB-5.1 X"),
        # A z that belongs to the title or the cast must survive.
        ("zoom  (2000) IMDB-7.1 X CAST - Jay Hernandez", "_zoom  (2000) IMDB-7.1 X CAST - Jay Hernandez"),
        # Already right.
        ("_A  (2000) IMDB-7.1 X", "_A  (2000) IMDB-7.1 X"),
    ])
    def test_reapply_rating_prefix(self, tmp_path, old, new):
        (tmp_path / old).mkdir()
        underscoreOperations.folderReapplyUnderscoreRating(str(tmp_path))
        assert [p.name for p in tmp_path.iterdir()] == [new]

    def test_existing_destination_is_not_overwritten(self, tmp_path):
        (tmp_path / "A  (2000) IMDB-7.1 X").mkdir()
        (tmp_path / "_A  (2000) IMDB-7.1 X").mkdir()
        underscoreOperations.folderReapplyUnderscoreRating(str(tmp_path))
        assert len(list(tmp_path.iterdir())) == 2

    def test_statistics_only_report(self, tmp_path, capsys):
        (tmp_path / "sub" / "A  (2000) IMDB-7.1 X").mkdir(parents=True)
        before = snapshot(tmp_path)
        underscoreOperations.rootFolderUnderscoreStatistics(str(tmp_path))
        assert "SHOULD BE HIGHER" in capsys.readouterr().out
        assert snapshot(tmp_path) == before

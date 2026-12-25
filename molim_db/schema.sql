-- MoLiM library database, schema version 1.
--
-- Plain SQLite with no dependency on Python: any language can create or read
-- a library from this file. See docs/DATABASE.md for the conventions.
--
--   * imdb_id is the stable key ('tt' + at least 7 digits). The integer ids
--     are internal to one database file; do not store them elsewhere.
--   * NULL means unknown. Zero is never used for "unknown".
--   * Dates are 'YYYY-MM-DD'; timestamps are UTC 'YYYY-MM-DDTHH:MM:SSZ'.
--   * Readers and writers must run "PRAGMA foreign_keys = ON" per connection.

PRAGMA application_id = 1299139661;  -- 'MoLM'
PRAGMA user_version = 1;

CREATE TABLE movies (
    id                INTEGER PRIMARY KEY,
    imdb_id           TEXT UNIQUE CHECK (imdb_id GLOB 'tt[0-9]*'),
    name              TEXT NOT NULL,      -- name MoLiM uses on disk
    imdb_name         TEXT,               -- official title
    year              INTEGER,
    release_date      TEXT,               -- ISO date, when it could be parsed
    release_date_text TEXT,               -- as written in the text file
    runtime_min       INTEGER,
    rating            REAL CHECK (rating BETWEEN 0 AND 10),
    votes             INTEGER CHECK (votes >= 0),
    top250_rank       INTEGER,
    box_office_text   TEXT,               -- as written; amounts in movie_box_office
    countries         TEXT,               -- 'USA, UK'
    languages         TEXT,
    plot              TEXT,
    saved_on          TEXT,               -- date the text file was written
    import_hash       TEXT,               -- lets a repeated import skip equal data
    created_at        TEXT NOT NULL,
    updated_at        TEXT NOT NULL
);

CREATE TABLE series (
    id                INTEGER PRIMARY KEY,
    imdb_id           TEXT UNIQUE CHECK (imdb_id GLOB 'tt[0-9]*'),
    name              TEXT NOT NULL,
    imdb_name         TEXT,
    year              INTEGER,
    num_seasons       INTEGER,
    runtime_min       INTEGER,
    rating            REAL CHECK (rating BETWEEN 0 AND 10),
    votes             INTEGER CHECK (votes >= 0),
    countries         TEXT,
    languages         TEXT,
    plot              TEXT,
    saved_on          TEXT,
    import_hash       TEXT,
    created_at        TEXT NOT NULL,
    updated_at        TEXT NOT NULL
);

CREATE TABLE seasons (
    id                INTEGER PRIMARY KEY,
    series_id         INTEGER NOT NULL REFERENCES series(id) ON DELETE CASCADE,
    season_number     INTEGER NOT NULL,
    num_episodes      INTEGER,
    UNIQUE (series_id, season_number)
);

CREATE TABLE episodes (
    id                INTEGER PRIMARY KEY,
    season_id         INTEGER NOT NULL REFERENCES seasons(id) ON DELETE CASCADE,
    episode_number    INTEGER NOT NULL,   -- position in the season file, from 1
    title             TEXT,
    air_date          TEXT,
    air_date_text     TEXT,
    year              INTEGER,
    rating            REAL CHECK (rating BETWEEN 0 AND 10),
    votes             INTEGER CHECK (votes >= 0),
    plot              TEXT,
    UNIQUE (season_id, episode_number)
);

CREATE TABLE people (
    id                INTEGER PRIMARY KEY,
    name              TEXT NOT NULL UNIQUE
);

CREATE TABLE genres (
    id                INTEGER PRIMARY KEY,
    name              TEXT NOT NULL UNIQUE
);

CREATE TABLE movie_people (
    movie_id          INTEGER NOT NULL REFERENCES movies(id) ON DELETE CASCADE,
    person_id         INTEGER NOT NULL REFERENCES people(id) ON DELETE CASCADE,
    role              TEXT NOT NULL CHECK (role IN ('director', 'producer', 'writer', 'actor')),
    position          INTEGER NOT NULL,   -- billing order within the role, from 1
    PRIMARY KEY (movie_id, role, person_id)
);

CREATE TABLE series_people (
    series_id         INTEGER NOT NULL REFERENCES series(id) ON DELETE CASCADE,
    person_id         INTEGER NOT NULL REFERENCES people(id) ON DELETE CASCADE,
    role              TEXT NOT NULL CHECK (role IN ('director', 'producer', 'writer', 'actor')),
    position          INTEGER NOT NULL,
    PRIMARY KEY (series_id, role, person_id)
);

CREATE TABLE movie_genres (
    movie_id          INTEGER NOT NULL REFERENCES movies(id) ON DELETE CASCADE,
    genre_id          INTEGER NOT NULL REFERENCES genres(id) ON DELETE CASCADE,
    position          INTEGER NOT NULL,
    PRIMARY KEY (movie_id, genre_id)
);

CREATE TABLE series_genres (
    series_id         INTEGER NOT NULL REFERENCES series(id) ON DELETE CASCADE,
    genre_id          INTEGER NOT NULL REFERENCES genres(id) ON DELETE CASCADE,
    position          INTEGER NOT NULL,
    PRIMARY KEY (series_id, genre_id)
);

-- Money amounts parsed from movies.box_office_text.
CREATE TABLE movie_box_office (
    movie_id          INTEGER NOT NULL REFERENCES movies(id) ON DELETE CASCADE,
    kind              TEXT NOT NULL CHECK (kind IN
                          ('budget', 'opening_weekend', 'gross_domestic', 'gross_worldwide')),
    amount            INTEGER NOT NULL,   -- whole currency units
    currency          TEXT NOT NULL,      -- 'USD', 'EUR', ... or the symbol as written
    PRIMARY KEY (movie_id, kind)
);

-- Where each title was found. One title can be in several folders. A title
-- with no rows here is no longer on disk.
CREATE TABLE movie_files (
    data_file         TEXT PRIMARY KEY,   -- full path of 'Film data - ....txt'
    folder_path       TEXT NOT NULL,
    movie_id          INTEGER NOT NULL REFERENCES movies(id) ON DELETE CASCADE
);

CREATE TABLE series_files (
    data_file         TEXT PRIMARY KEY,   -- full path of 'Series data - ....txt'
    folder_path       TEXT NOT NULL,
    series_id         INTEGER NOT NULL REFERENCES series(id) ON DELETE CASCADE
);

CREATE INDEX idx_movies_year          ON movies(year);
CREATE INDEX idx_movies_rating        ON movies(rating);
CREATE INDEX idx_movies_votes         ON movies(votes);
CREATE INDEX idx_series_rating        ON series(rating);
CREATE INDEX idx_movie_people_person  ON movie_people(person_id, role);
CREATE INDEX idx_series_people_person ON series_people(person_id, role);
CREATE INDEX idx_movie_genres_genre   ON movie_genres(genre_id);
CREATE INDEX idx_series_genres_genre  ON series_genres(genre_id);
CREATE INDEX idx_movie_files_movie    ON movie_files(movie_id);
CREATE INDEX idx_series_files_series  ON series_files(series_id);

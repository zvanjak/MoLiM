import argparse
import os
import sys

import config
import IMDBMovieData
import fileOperations 
import imdbAccess
import FolderWithMovies
import RootFolder 
import myFolders 
import processing 
import movieStatistics 
import reports


def printDirectorsStatistics():
    root = RootFolder.RootFolder("Directors")

    root.loadDataFromListOfFolders(
        myFolders.actorsFolders +
        myFolders.genresFolders +
        myFolders.decadesFolders +
        myFolders.directorsFolders +
        myFolders.getSeriesFolderNames() +
        [r"E:\DONE", r"Z:\Movies\FILMOVI\_____GOOD DONE"]
    )

    tuplesList = []

    listDirectors = myFolders.getMiscDirectorsList() + myFolders.directorsList
    listDirectors.sort()
    
    for director in listDirectors:
        listMovies = root.getMoviesWithRatingHigherThanWithGivenDirector(5.0, director)
        listMovies.sort(key=lambda x: x.rating, reverse=True)
        if len(listMovies) > 0:
            sum = 0.0
            for movie in listMovies[0:10]:      # 10 best movies
                sum += movie.rating
            newTuple = (director, sum / len(listMovies[0:10]))
            tuplesList.append(newTuple)
        else:
            print("     -----------------                   NO MOVIES FOR DIRECTOR - ", director)

    tuplesList.sort(key=lambda x: x[1], reverse=True)

    ordNum = 0
    for tup in tuplesList:
        director = tup[0]
        ordNum += 1
        print("-----------------------------------------------------------------")
        print("{0} - DIRECTOR - {1}".format(ordNum, director))
        print("-----------------------------------------------------------------")

        listMovies = root.getMoviesWithRatingHigherThanWithGivenDirector(5.0, director)
        listMovies.sort(key=lambda x: x.rating, reverse=True)
        IMDBMovieData.printMoviesList(listMovies[0:10])
        print("AVG = ", tup[1])


def printActorsStatistics():
    root = RootFolder.RootFolder("Other actors")
    seriesFolders = myFolders.getSeriesFolderNames()
    listActors = myFolders.getMiscActorsList() + myFolders.actorsList
    listActors.sort()
    root.loadDataFromListOfFolders(
        myFolders.actorsFolders +
        myFolders.genresFolders +
        myFolders.decadesFolders +
        myFolders.directorsFolders +
        [r"E:\DONE", r"Z:\Movies\FILMOVI\_____GOOD DONE"] +
        seriesFolders
    )

    tuplesList = []

    for actor in listActors:
        listMovies = root.getMoviesWithRatingHigherThanWithGivenActor(5.0, actor)
        listMovies.sort(key=lambda x: x.rating, reverse=True)
        if len(listMovies) > 0:
            sum = 0.0
            for movie in listMovies[0:10]:
                sum += movie.rating
            newTuple = (actor, sum / len(listMovies[0:10]))
            tuplesList.append(newTuple)
        else:
            print("     -----------------                   NO MOVIES FOR ACTOR - ", actor)

    tuplesList.sort(key=lambda x: x[1], reverse=True)

    ordNum = 0
    for tup in tuplesList:
        actor = tup[0]
        ordNum += 1
        print("-----------------------------------------------------------------")
        print("{0} - ACTOR - {1}".format(ordNum, actor))
        print("-----------------------------------------------------------------")

        listMovies = root.getMoviesWithRatingHigherThanWithGivenActor(5.0, actor)
        listMovies.sort(key=lambda x: x.rating, reverse=True)
        IMDBMovieData.printMoviesList(listMovies[0:10])
        print("AVG = ", tup[1])


def printAllActorsMovies():
    root = RootFolder.RootFolder("Other actors")
    seriesFolders = myFolders.getSeriesFolderNames()
    listActors = myFolders.actorsList  # + myFolders.getMiscActorsList()
    listActors.sort()
    root.loadDataFromListOfFolders(
        myFolders.actorsFolders +
        myFolders.genresFolders +
        myFolders.decadesFolders +
        myFolders.directorsFolders +
        [r"E:\DONE", r"Z:\Movies\FILMOVI\_____GOOD DONE"] +
        seriesFolders
    )

    tuplesList = []

    for actor in listActors:
        listMovies = root.getMoviesWithRatingHigherThanWithGivenActor(5.0, actor)
        listMovies.sort(key=lambda x: x.rating, reverse=True)
        if len(listMovies) > 0:
            sum = 0.0
            for movie in listMovies:
                sum += movie.rating
            newTuple = (actor, sum / len(listMovies))
            tuplesList.append(newTuple)
        else:
            print("     -----------------                   NO MOVIES FOR ACTOR - ", actor)

    tuplesList.sort(key=lambda x: x[1], reverse=True)

    ordNum = 0
    for tup in tuplesList:
        actor = tup[0]
        ordNum += 1
        print("-----------------------------------------------------------------")
        print("{0} - ACTOR - {1}".format(ordNum, actor))
        print("-----------------------------------------------------------------")

        listMovies = root.getMoviesWithRatingHigherThanWithGivenActor(5.0, actor)
        listMovies.sort(key=lambda x: x.rating, reverse=True)
        IMDBMovieData.printMoviesList(listMovies)
        print("AVG = ", tup[1])


def parseArguments(argv=None):
    parser = argparse.ArgumentParser(
        description="Look up every movie or series folder inside FOLDER and rename "
                    "it to include its year, rating, genres and cast. "
                    "Only previews the renames unless --apply is given.")
    parser.add_argument("kind", choices=["movies", "series"],
                        help="what the folders inside FOLDER are")
    parser.add_argument("folder", metavar="FOLDER",
                        help="folder whose subfolders should be processed")
    parser.add_argument("--apply", action="store_true",
                        help="save the data files and rename the folders")
    args = parser.parse_args(argv)

    if not os.path.isdir(args.folder):
        parser.error("folder does not exist: " + args.folder)

    args.folder = os.path.abspath(args.folder)
    if os.path.dirname(args.folder) == args.folder:
        parser.error("refusing to process the root of a drive: " + args.folder)

    return args


def main(argv=None):
    args = parseArguments(argv)

    try:
        config.get_settings().require_api_keys()
    except config.ConfigError as e:
        print("ERROR:", e, file=sys.stderr)
        return 2

    process = processing.processSeriesFolder if args.kind == "series" else processing.processFolder
    if args.apply:
        process(args.folder)
    else:
        planned = process(args.folder, dry_run=True)
        print("PREVIEW ONLY - nothing was changed. {0} folder(s) would be renamed.".format(len(planned)))
        print("Run the same command with --apply to rename them.")
    return 0


if __name__ == "__main__":
    sys.exit(main())

# Commented out examples - kept for reference
# movieStatistics.folderStatistics(r"Z:\Movies\FILMOVI\_1970's")
# movieStatistics.rootFolderStatistics(r"Z:\Movies\FILMOVI")
# movieStatistics.folderSizeStatistic(r"Z:\Movies\FILMOVI\_1970's")
# movieStatistics.printBigFiles()
# movieStatistics.printDecadesStatistics(r"Z:\Movies\FILMOVI\_1970's")
# movieStatistics.printRootDecadesStatistics(r"Z:\Movies\FILMOVI")
# printActorsStatistics()
# printDirectorsStatistics()
# printAllActorsMovies()

# reports.rootFolderReportNoIMDBData(r"E:\NEW MOVIES")
# reports.rootFolderReportNotDone(r"Z:\Movies\FILMOVI")

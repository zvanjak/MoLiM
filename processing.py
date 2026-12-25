from datetime import date

import time
import random
import os

import fileOperations
import FolderWithMovies
import IMDBMovieData
import imdbAccess
import myFolders


def _printFolderHeader(folderName):
  print("------------------------------------------")
  print("------", folderName, "------")
  print("------------------------------------------")


def _listSubFolders(folderName, dry_run):
  """Put loose videos into folders of their own, then list all subfolders.

  In a dry run nothing is moved; the folders that would be created are
  included in the list, so the preview covers them too.
  """
  if dry_run:
    newFolders = fileOperations.previewLooseVideoPromotion(folderName)
  else:
    newFolders = []
    promoted = fileOperations.promoteLooseVideoFilesToFolders(folderName)
    if promoted:
      print(f"Promoted {promoted} loose video file(s) into folders.")

  return [ f.name for f in os.scandir(folderName) if f.is_dir() ] + newFolders


def _previewRename(folderName, origName, newName, plannedNames):
  """Print one rename a real run would do. plannedNames collects the new
  names, to catch two folders that would end up with the same one."""
  print("  FROM: ", origName)
  print("  TO:   ", newName)
  if newName in plannedNames or os.path.isdir(os.path.join(folderName, newName)):
    print("  WOULD NOT RENAME: a folder with the new name already exists")
  else:
    plannedNames.append(newName)
  print()


def processSeriesFolder(folderName, dry_run=False):
  """Fetch data for every series folder in folderName, save it and rename the
  folder. With dry_run=True only print the renames; nothing is changed in
  folderName. Returns the list of new names planned by a dry run."""
  _printFolderHeader(folderName)
  plannedNames = []

  for seriesFolderName in _listSubFolders(folderName, dry_run):
    if seriesFolderName.find("IMDB") == -1:
      print(seriesFolderName)

      (searchSeriesName, year) = fileOperations.getMovieNameFromFolder(seriesFolderName)
      # Series folders frequently have no year in the name; fall back
      # to the folder name itself when the parser yields an empty title.
      if not searchSeriesName:
        searchSeriesName = seriesFolderName

      series_data = imdbAccess.fetchSeriesData(searchSeriesName)
    
      if series_data.name != "":
        print("Found series")
        if dry_run:
          _previewRename(folderName, seriesFolderName, fileOperations.getSeriesFolderNameFromMovieData(series_data), plannedNames)
        else:
          fileOperations.saveSeriesDataAndRenameFolder(series_data,folderName,seriesFolderName)

  return plannedNames


def processFolder(folderName, dry_run=False):
  """Fetch data for every movie folder in folderName, save it and rename the
  folder. With dry_run=True only print the renames; nothing is changed in
  folderName. Returns the list of new names planned by a dry run."""
  _printFolderHeader(folderName)
  plannedNames = []

  for movieFolderName in _listSubFolders(folderName, dry_run):
    if movieFolderName.find("IMDB") == -1:
      print(movieFolderName)

      (searchMovieName, year) = fileOperations.getMovieNameFromFolder(movieFolderName)

      movie_data = imdbAccess.fetchMovieData(searchMovieName, year)
    
      if movie_data.name != "":
        if dry_run:
          _previewRename(folderName, movieFolderName, fileOperations.getMovieFolderNameFromMovieData(movie_data), plannedNames)
        else:
          fileOperations.saveMovieDataAndRenameFolder(movie_data,folderName,movieFolderName)

  return plannedNames


def processListOfFolders(foldersList, dry_run=False):
  for folderName in foldersList:
    processFolder(folderName, dry_run)

# Rechecking folder IMDB data
def folderRecheckDataWithIMDB(folderName):
  print("------", folderName, "------")
  print("------------------------------------------")

  movieSubFolders = [ f.name for f in os.scandir(folderName) if f.is_dir() ]

  for movieFolderName in movieSubFolders:
    if movieFolderName.find("IMDB") != -1:
      # The recheck looks titles up as movies, so a series would be matched
      # to (and renamed after) some unrelated film.
      if fileOperations.isSeriesFolderName(movieFolderName):
        print("SKIPPING SERIES - ", movieFolderName)
        continue

      ind1 = movieFolderName.find("(")
      ind2 = movieFolderName.find(")")
      imdb_name_raw = movieFolderName[0:ind1-1]
      if imdb_name_raw.startswith("zzz"):
        imdb_name1 = movieFolderName[4:ind1-1]
      else:
        imdb_name1 = imdb_name_raw
      imdb_name = imdb_name1.strip("_")
      year_str  = movieFolderName[ind1+1:ind2]
      
      # TODO - provjeriti ima li movieID,ako ima, onda nista
      if fileOperations.doesFilmDataHasMovieID(folderName, movieFolderName, imdb_name, int(year_str)) :
        continue

      print("-----------------------------------------------------")
      print("\nReal movie name: " + imdb_name)
      print("Year           : " + year_str)
      movie_data = imdbAccess.fetchMovieData(imdb_name, int(year_str))

      if movie_data.name == "":
        print("SLEEPING 5-10 seconds :(((((")
        time.sleep(5 + random.randrange(0,5))
      else:
        # produce novi naziv direktorija
        newDirName = fileOperations.getMovieFolderNameFromMovieData(movie_data)

        # usporedi s movieFileName
        if newDirName != movieFolderName:
          print("AHAAAA")
          print(newDirName)
          print(movieFolderName)

          # formirati TXT datoteku s podacima
          fileOperations.saveTXTWithMovieData(movie_data, folderName, movieFolderName)

          # i sad idemo preimenovati direktorij
          origDir = os.path.join(folderName, movieFolderName)
          destDir = os.path.join(folderName, newDirName)

          # provjeriti da li već postoji dest dir
          if os.path.isdir(destDir):
            print("\n\nDESTINATION DIR ALREADY EXISTS!!!!!!\n\n")
          else:
            print("RENAMING - ", origDir, destDir)
            os.rename(origDir, destDir)
        else:
          fileOperations.saveTXTWithMovieData(movie_data, folderName, movieFolderName)


        time.sleep(5 + random.randrange(0,5))

# Rechecking root folder IMDB data
def rootFolderRecheckDataWithIMDB(rootFolderName):
  print("------", rootFolderName, "------")
  
  rootSubFolders = [ f.path for f in os.scandir(rootFolderName) if f.is_dir() ]

  for folderName in rootSubFolders:
    folderRecheckDataWithIMDB(folderName)


# Only lists each director's movies for now; it does not copy anything yet.
def copyDirectors(foldersList):
  listDirectors = myFolders.getMiscDirectorsList() + myFolders.directorsList
  listDirectors.sort()
  
  for folder in foldersList:
    print("--------------------------------------------")
    print(folder)
    print("--------------------------------------------")

    folderObj = FolderWithMovies.FolderWithMovies(folder)
    folderObj.loadData()

    for director in listDirectors:
      listMovies = folderObj.getMoviesWithRatingHigherThanWithGivenDirector(5.0, director)
      if len(listMovies) > 0:
        print(director)
        IMDBMovieData.printMoviesList(listMovies)
      #for movie in listMovies:
        # treba mi lista foldera za svakog directora
        #print("FROM - ")


def reprocessFolderIMDBData(folderName):
  print("------------------------------------------")
  print("------", folderName, "------")
  print("------------------------------------------")

  movieSubFolders = [ f.name for f in os.scandir(folderName) if f.is_dir() ]

  for movieFolderName in movieSubFolders:
    if movieFolderName.find("IMDB") != -1:
      print(movieFolderName)

      (searchMovieName, year) = fileOperations.getNameYearFromNameWithIMDB(movieFolderName)

      movieID = fileOperations.getMovieIDFromFilmData(folderName, movieFolderName, searchMovieName, year)

      if movieID != None :
        print("Processing:   " + searchMovieName, "  (", year, ")")
        
        movie_data = imdbAccess.fetchMovieDataByMovieID(searchMovieName, movieID)

        if movie_data.name != "":
          fileOperations.saveTXTWithMovieData(movie_data, folderName, movieFolderName)

        time.sleep(2 + random.randrange(0,3))

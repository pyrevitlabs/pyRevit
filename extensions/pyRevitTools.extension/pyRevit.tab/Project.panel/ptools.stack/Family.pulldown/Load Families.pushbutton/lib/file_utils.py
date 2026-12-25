# -*- coding: utf-8 -*-
"""Search a folder tree for files."""

import fnmatch
import os
import re

from pyrevit import script

logger = script.get_logger()


class FileFinder:
    """Collects the absolute paths of the files under a folder.

    Attributes:
        directory (str): absolute path of the folder that is searched
        paths (set[str]): absolute paths found so far
    """

    def __init__(self, directory):
        self.directory = directory
        self.paths = set()

    def search(self, pattern):
        """Add every file under the folder and its subfolders that matches the glob pattern."""
        for root, _, files in os.walk(self.directory):
            for filename in fnmatch.filter(files, pattern):
                path = os.path.join(root, filename)
                logger.debug("Found file: {}".format(path))
                self.paths.add(path)
        if not self.paths:
            logger.debug('No {} files in "{}" found.'.format(pattern, self.directory))

    def exclude_by_pattern(self, pattern):
        """Drop the paths that match the regular expression."""
        exclude = re.compile(pattern).match
        self.paths = {path for path in self.paths if not exclude(path)}

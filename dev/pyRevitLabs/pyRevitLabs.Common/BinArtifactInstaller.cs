using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

using pyRevitLabs.NLog;

namespace pyRevitLabs.Common {
    public enum BinArtifactInstallMode {
        Clone,
        Update,
    }

    public static class BinArtifactInstaller {
        private static readonly Logger logger = LogManager.GetCurrentClassLogger();

        public static void InstallForClone(
            string clonePath,
            string repoId,
            string commitSha,
            string branchName,
            BinArtifactInstallMode mode = BinArtifactInstallMode.Clone,
            bool allowBranchFallback = true) {
            if (string.IsNullOrWhiteSpace(clonePath))
                throw new PyRevitException("Clone path can not be null.");

            if (mode == BinArtifactInstallMode.Update
                && GitInstaller.IsValidRepo(clonePath)
                && GitInstaller.IsLocalAheadOfTrackingBranch(clonePath)) {
                logger.Warn(
                    "Local clone is ahead of its remote tracking branch. Skipping binary download. "
                    + "Build locally with \"dotnet run -- ci\" in the build folder of the repository, "
                    + "or push your commits and wait for CI.");
                return;
            }

            var normalizedSha = NormalizeSha(commitSha);
            logger.Info("Downloading pre-built binaries for commit {0}...", normalizedSha);

            var tempZip = Path.Combine(
                Path.GetTempPath(),
                string.Format("pyrevit-bin-{0}.zip", Guid.NewGuid().ToString("N")));
            var tempExtract = Path.Combine(
                Path.GetTempPath(),
                string.Format("pyrevit-bin-{0}", Guid.NewGuid().ToString("N")));

            var usedBranchFallback = false;
            var downloaded = false;

            try {
                downloaded = TryDownloadPublicRelease(repoId, normalizedSha, branchName, mode, clonePath,
                    allowBranchFallback, tempZip, out usedBranchFallback);

                if (!downloaded && !string.IsNullOrWhiteSpace(GithubAPI.AuthToken)) {
                    downloaded = GithubNuGetBinAPI.TryDownloadPackageZip(
                        PyRevitLabsConsts.OriginalRepoId,
                        normalizedSha,
                        tempZip);
                }

                if (!downloaded)
                    downloaded = TryDownloadFromActionsArtifact(
                        repoId,
                        normalizedSha,
                        branchName,
                        mode,
                        clonePath,
                        allowBranchFallback,
                        tempZip,
                        out usedBranchFallback);

                if (!downloaded) {
                    throw new pyRevitBinArtifactNotFoundException(
                        string.Format(
                            "Could not find pre-built binaries for commit \"{0}\" on ref \"{1}\". "
                            + "Wait for CI on develop/master, clone a published v* GitHub Release, "
                            + "or run \"dotnet run -- ci\" in the build folder of the clone.",
                            normalizedSha,
                            branchName));
                }

                ExtractArtifactIntoClone(tempExtract, tempZip, clonePath);
                if (usedBranchFallback)
                    logger.Info("Installed pre-built binaries from branch fallback.");
                else
                    logger.Info("Clone ready — no local build required.");
            }
            finally {
                SafeDelete(tempZip);
                SafeDeleteDirectory(tempExtract);
            }
        }

        /// <summary>
        /// Installs the CI binaries that match the head commit of a git clone, replacing its <c>bin</c> folder.
        /// </summary>
        /// <param name="clonePath">The clone folder.</param>
        /// <param name="repoUrl">The repository url, or null to read the clone's origin remote.</param>
        /// <param name="mode">Whether the clone is new or being updated.</param>
        /// <param name="branchName">The branch to resolve binaries for, or null for the checked-out branch.</param>
        /// <exception cref="PyRevitException">
        /// No <paramref name="repoUrl"/> was given and the clone has no origin remote.
        /// </exception>
        /// <exception cref="pyRevitBinArtifactNotFoundException">No CI binaries exist for the clone's commit.</exception>
        public static void InstallForRepoClone(
            string clonePath,
            string repoUrl,
            BinArtifactInstallMode mode,
            string branchName = null) {
            var effectiveUrl = repoUrl ?? GitInstaller.GetRemoteUrl(clonePath, PyRevitLabsConsts.DefaultRemoteName);
            if (effectiveUrl == null)
                throw new PyRevitException(string.Format("Clone \"{0}\" has no origin remote.", clonePath));
            var repoId = GithubRepoHelper.ParseRepoId(effectiveUrl);
            var resolvedBranch = !string.IsNullOrWhiteSpace(branchName)
                ? branchName
                : (GitInstaller.GetCheckedoutBranch(clonePath) ?? PyRevitLabsConsts.TargetBranch);
            var commitSha = GitInstaller.GetHeadCommit(clonePath);
            InstallForClone(clonePath, repoId, commitSha, resolvedBranch, mode: mode);
        }

        public static void InstallForImageClone(
            string clonePath,
            string repoId,
            string branchName,
            BinArtifactInstallMode mode = BinArtifactInstallMode.Clone) {
            var commitSha = GithubActionsAPI.GetCommitShaForBranch(repoId, branchName);
            InstallForClone(clonePath, repoId, commitSha, branchName, mode: mode);
        }

        private static bool TryDownloadPublicRelease(
            string repoId,
            string normalizedSha,
            string branchName,
            BinArtifactInstallMode mode,
            string clonePath,
            bool allowBranchFallback,
            string destPath,
            out bool usedBranchFallback) {
            usedBranchFallback = false;

            var releaseRepos = BinArtifactSupport.GetReleaseDownloadRepos(repoId);
            var isVersionTag = BinArtifactSupport.IsVersionTagRef(branchName);

            if (isVersionTag && TryDownloadVersionTagBin(releaseRepos.Take(1), branchName, destPath))
                return true;

            var shaAsset = GithubReleaseBinAPI.BuildShaAssetName(normalizedSha);
            foreach (var releaseRepoId in releaseRepos) {
                if (GithubReleaseBinAPI.TryDownloadReleaseAsset(releaseRepoId, shaAsset, destPath)) {
                    if (BinArtifactSupport.IsForkRepo(repoId)
                        && string.Equals(releaseRepoId, PyRevitLabsConsts.OriginalRepoId, StringComparison.OrdinalIgnoreCase)) {
                        logger.Info("Installed pre-built binaries from upstream release for synced fork.");
                    }
                    return true;
                }
            }

            if (isVersionTag && TryDownloadVersionTagBin(releaseRepos.Skip(1), branchName, destPath))
                return true;

            if (!allowBranchFallback || !BinArtifactSupport.IsSupportedCiBinBranch(branchName))
                return false;

            if (mode == BinArtifactInstallMode.Update
                && GitInstaller.IsValidRepo(clonePath)
                && !GitInstaller.IsSyncedWithTrackingBranch(clonePath)) {
                logger.Warn(
                    "No public release asset for commit {0} and clone is not synced with remote. "
                    + "Skipping branch fallback. Build locally or push and wait for CI.",
                    normalizedSha);
                return false;
            }

            logger.Warn(
                "No release asset for {0}; trying latest CI build on {1} "
                + "(warning: may differ slightly from source).",
                normalizedSha,
                branchName);

            var branchAsset = GithubReleaseBinAPI.BuildBranchLatestAssetName(branchName);
            foreach (var releaseRepoId in BinArtifactSupport.GetReleaseDownloadRepos(repoId)) {
                if (GithubReleaseBinAPI.TryDownloadReleaseAsset(releaseRepoId, branchAsset, destPath)) {
                    usedBranchFallback = true;
                    return true;
                }
            }

            return false;
        }

        private static bool TryDownloadVersionTagBin(
            IEnumerable<string> releaseRepoIds,
            string tagName,
            string destPath) {
            var tagAsset = GithubReleaseBinAPI.BuildVersionTagBinAssetName(tagName);
            foreach (var releaseRepoId in releaseRepoIds) {
                if (GithubReleaseBinAPI.TryDownloadReleaseAsset(
                    releaseRepoId,
                    tagAsset,
                    destPath,
                    releaseTag: tagName)) {
                    logger.Info("Installed signed binaries from GitHub Release \"{0}\".", tagName);
                    return true;
                }
            }

            return false;
        }

        private static bool TryDownloadFromActionsArtifact(
            string repoId,
            string normalizedSha,
            string branchName,
            BinArtifactInstallMode mode,
            string clonePath,
            bool allowBranchFallback,
            string destPath,
            out bool usedBranchFallback) {
            usedBranchFallback = false;

            if (string.IsNullOrWhiteSpace(GithubAPI.AuthToken)) {
                logger.Debug(
                    "Skipping GitHub Actions artifact fallback (GITHUBTOKEN not set). "
                    + "Use a public fork with Release assets or build locally.");
                return false;
            }

            var artifactName = GithubActionsAPI.UnsignedBinArtifactPrefix + normalizedSha;
            var artifact = GithubActionsAPI.FindArtifactByName(repoId, artifactName);

            if (artifact == null && allowBranchFallback && BinArtifactSupport.IsSupportedCiBinBranch(branchName)) {
                if (mode == BinArtifactInstallMode.Update
                    && GitInstaller.IsValidRepo(clonePath)
                    && !GitInstaller.IsSyncedWithTrackingBranch(clonePath)) {
                    logger.Warn(
                        "No CI artifact for commit {0} and clone is not synced with remote. "
                        + "Skipping branch fallback.",
                        normalizedSha);
                    return false;
                }

                logger.Warn(
                    "No Actions artifact for {0}; using latest successful CI build on {1}.",
                    normalizedSha,
                    branchName);
                artifact = GithubActionsAPI.FindLatestBranchArtifact(repoId, branchName);
                usedBranchFallback = artifact != null;
            }

            if (artifact == null)
                return false;

            GithubActionsAPI.DownloadArtifactZip(repoId, artifact.Id, destPath);
            return true;
        }

        private static void ExtractArtifactIntoClone(string tempExtract, string artifactZipPath, string clonePath) {
            if (Directory.Exists(tempExtract))
                CommonUtils.DeleteDirectory(tempExtract, verbose: false);

            ZipFile.ExtractToDirectory(artifactZipPath, tempExtract);

            var binSource = BinArtifactSupport.ResolveBinSourceRoot(tempExtract);
            BinArtifactSupport.SwapBinDirectory(clonePath, binSource);
        }

        private static string NormalizeSha(string commitSha) {
            if (string.IsNullOrWhiteSpace(commitSha))
                throw new PyRevitException("Commit SHA is required to resolve CI binaries.");
            return commitSha.Trim();
        }

        private static void SafeDelete(string path) {
            try {
                if (CommonUtils.VerifyFile(path))
                    File.Delete(path);
            }
            catch (Exception ex) {
                logger.Debug("Could not delete temp file \"{0}\" | {1}", path, ex.Message);
            }
        }

        private static void SafeDeleteDirectory(string path) {
            try {
                if (CommonUtils.VerifyPath(path))
                    CommonUtils.DeleteDirectory(path, verbose: false);
            }
            catch (Exception ex) {
                logger.Debug("Could not delete temp directory \"{0}\" | {1}", path, ex.Message);
            }
        }
    }
}

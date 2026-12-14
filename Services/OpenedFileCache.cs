using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LiveDrive.Helpers;
using LiveDrive.Models;
using Windows.Data.Json;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.Core;
using Windows.Storage;

namespace LiveDrive.Services
{
    // Keeps local copies of recently opened OneDrive files under their real names so reopening is
    // instant, works without a connection, and the app that opens them shows the original name.
    public sealed class OpenedFileCache
    {
        public const long MaximumCacheBytes = 250L * 1024 * 1024;
        public const long MaximumCachedFileBytes = 100L * 1024 * 1024;
        private const string CacheFolderName = "OpenedFiles";
        private const string IndexFileName = "index.json";
        private const string TemporaryOpenFolderName = "Open";
        private static readonly TimeSpan TemporaryOpenFileLifetime = TimeSpan.FromDays(1);
        private readonly SemaphoreSlim _lock = new SemaphoreSlim(1);
        // Folders with a download still in progress; only read or changed while holding _lock.
        private readonly HashSet<string> _activeFolders = new HashSet<string>(StringComparer.Ordinal);

        public async Task<StorageFile> TryGetCachedFileAsync(DriveItem item)
        {
            await _lock.WaitAsync();
            try
            {
                var folder = await GetCacheFolderAsync();
                var entries = await LoadIndexAsync(folder);
                var entry = entries.FirstOrDefault(candidate => candidate.ItemId == item.Id);
                if (entry == null)
                {
                    return null;
                }

                var file = IsCurrent(entry, item) ? await TryGetEntryFileAsync(folder, entry) : null;
                if (file == null)
                {
                    entries.Remove(entry);
                    await DeleteEntryFolderAsync(folder, entry);
                }
                else
                {
                    entry.LastUsed = DateTimeOffset.UtcNow.UtcTicks;
                }
                await SaveIndexAsync(folder, entries);
                return file;
            }
            finally
            {
                _lock.Release();
            }
        }

        public async Task<StorageFile> GetFileAsync(DriveItem item, IGraphClient graph, IProgress<double> progress,
            CancellationToken cancellationToken)
        {
            var cached = await TryGetCachedFileAsync(item);
            if (cached != null)
            {
                progress?.Report(1);
                return cached;
            }

            var fileName = FileTypes.GetSafeFileName(item.Name);
            if (item.Size > MaximumCachedFileBytes)
            {
                return await DownloadTemporaryFileAsync(item, graph, fileName, progress, cancellationToken);
            }

            // Every download gets its own folder so overlapping or cancelled downloads of the same item
            // (for example, quickly swiping between photos) can never delete each other's files.
            var itemPrefix = GetEntryFolderPrefix(item.Id);
            var folderName = itemPrefix + Guid.NewGuid().ToString("N").Substring(0, 8);
            await SetFolderActiveAsync(folderName, true);
            StorageFolder cacheFolder;
            StorageFile partial;
            try
            {
                cacheFolder = await GetCacheFolderAsync();
                var entryFolder = await cacheFolder.CreateFolderAsync(folderName, CreationCollisionOption.FailIfExists);
                try
                {
                    partial = await entryFolder.CreateFileAsync(fileName + ".partial", CreationCollisionOption.ReplaceExisting);
                    await graph.DownloadToAsync(item, partial, progress, cancellationToken);
                    await partial.RenameAsync(fileName, NameCollisionOption.ReplaceExisting);
                }
                catch
                {
                    await TryDeleteAsync(entryFolder);
                    throw;
                }
            }
            catch
            {
                await SetFolderActiveAsync(folderName, false);
                throw;
            }

            await _lock.WaitAsync();
            try
            {
                var entries = await LoadIndexAsync(cacheFolder);
                foreach (var replaced in entries.Where(entry => entry.ItemId == item.Id).ToList())
                {
                    entries.Remove(replaced);
                    if (!_activeFolders.Contains(replaced.FolderName))
                    {
                        await DeleteEntryFolderAsync(cacheFolder, replaced);
                    }
                }
                // Older copies of this item (including ones a previous attempt could not delete because
                // they were open elsewhere) are removed now; anything still locked is retried next time.
                // Downloads of the same item that are still running are left alone.
                foreach (var older in await cacheFolder.GetFoldersAsync())
                {
                    if (older.Name != folderName && older.Name.StartsWith(itemPrefix, StringComparison.Ordinal) &&
                        !_activeFolders.Contains(older.Name))
                    {
                        await TryDeleteAsync(older);
                    }
                }
                var added = new CacheEntry
                {
                    ItemId = item.Id,
                    FolderName = folderName,
                    FileName = fileName,
                    LastModified = item.LastModified ?? string.Empty,
                    Size = item.Size,
                    LastUsed = DateTimeOffset.UtcNow.UtcTicks
                };
                entries.Add(added);
                foreach (var stale in entries.Where(entry => entry != added)
                    .OrderBy(entry => entry.LastUsed).ToList())
                {
                    if (entries.Sum(entry => entry.Size) <= MaximumCacheBytes)
                    {
                        break;
                    }
                    entries.Remove(stale);
                    await DeleteEntryFolderAsync(cacheFolder, stale);
                }
                await SaveIndexAsync(cacheFolder, entries);
            }
            finally
            {
                _activeFolders.Remove(folderName);
                _lock.Release();
            }

            return partial;
        }

        private async Task SetFolderActiveAsync(string folderName, bool active)
        {
            await _lock.WaitAsync();
            try
            {
                if (active)
                {
                    _activeFolders.Add(folderName);
                }
                else
                {
                    _activeFolders.Remove(folderName);
                }
            }
            finally
            {
                _lock.Release();
            }
        }

        public async Task ClearAsync()
        {
            await _lock.WaitAsync();
            try
            {
                var cacheFolder = await ApplicationData.Current.LocalCacheFolder.TryGetItemAsync(CacheFolderName);
                if (cacheFolder != null)
                {
                    await cacheFolder.DeleteAsync(StorageDeleteOption.PermanentDelete);
                }
                var openFolder = await ApplicationData.Current.TemporaryFolder.TryGetItemAsync(TemporaryOpenFolderName);
                if (openFolder != null)
                {
                    await openFolder.DeleteAsync(StorageDeleteOption.PermanentDelete);
                }
            }
            catch (Exception)
            {
                // A file still open in another app can block deletion; it is retried next time.
            }
            finally
            {
                _lock.Release();
            }
        }

        private static async Task<StorageFile> DownloadTemporaryFileAsync(DriveItem item, IGraphClient graph,
            string fileName, IProgress<double> progress, CancellationToken cancellationToken)
        {
            var openFolder = await ApplicationData.Current.TemporaryFolder.CreateFolderAsync(
                TemporaryOpenFolderName, CreationCollisionOption.OpenIfExists);
            await DeleteExpiredTemporaryFoldersAsync(openFolder);
            var folder = await openFolder.CreateFolderAsync(Guid.NewGuid().ToString("N"), CreationCollisionOption.FailIfExists);
            var file = await folder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting);
            try
            {
                await graph.DownloadToAsync(item, file, progress, cancellationToken);
                return file;
            }
            catch
            {
                await TryDeleteAsync(folder);
                throw;
            }
        }

        private static async Task DeleteExpiredTemporaryFoldersAsync(StorageFolder openFolder)
        {
            try
            {
                foreach (var folder in await openFolder.GetFoldersAsync())
                {
                    if (DateTimeOffset.Now - folder.DateCreated > TemporaryOpenFileLifetime)
                    {
                        await TryDeleteAsync(folder);
                    }
                }
            }
            catch (Exception)
            {
                // Cleanup is best-effort; Windows also clears the temporary folder.
            }
        }

        private static bool IsCurrent(CacheEntry entry, DriveItem item)
        {
            return entry.Size == item.Size &&
                string.Equals(entry.LastModified, item.LastModified ?? string.Empty, StringComparison.Ordinal);
        }

        private static async Task<StorageFile> TryGetEntryFileAsync(StorageFolder cacheFolder, CacheEntry entry)
        {
            var folder = await cacheFolder.TryGetItemAsync(entry.FolderName) as StorageFolder;
            return folder == null ? null : await folder.TryGetItemAsync(entry.FileName) as StorageFile;
        }

        private static async Task DeleteEntryFolderAsync(StorageFolder cacheFolder, CacheEntry entry)
        {
            var folder = await cacheFolder.TryGetItemAsync(entry.FolderName);
            if (folder != null)
            {
                await TryDeleteAsync(folder);
            }
        }

        private static async Task TryDeleteAsync(IStorageItem item)
        {
            try
            {
                await item.DeleteAsync(StorageDeleteOption.PermanentDelete);
            }
            catch (Exception)
            {
                // The file may still be open in the app that displayed it.
            }
        }

        private static async Task<StorageFolder> GetCacheFolderAsync()
        {
            return await ApplicationData.Current.LocalCacheFolder.CreateFolderAsync(
                CacheFolderName, CreationCollisionOption.OpenIfExists);
        }

        private static string GetEntryFolderPrefix(string itemId)
        {
            var hash = HashAlgorithmProvider.OpenAlgorithm(HashAlgorithmNames.Sha256)
                .HashData(CryptographicBuffer.ConvertStringToBinary(itemId ?? string.Empty, BinaryStringEncoding.Utf8));
            return CryptographicBuffer.EncodeToHexString(hash).Substring(0, 24) + "-";
        }

        private async Task<List<CacheEntry>> LoadIndexAsync(StorageFolder cacheFolder)
        {
            var entries = new List<CacheEntry>();
            var file = await cacheFolder.TryGetItemAsync(IndexFileName) as StorageFile;
            if (file == null)
            {
                return entries;
            }

            try
            {
                foreach (var value in JsonArray.Parse(await FileIO.ReadTextAsync(file)))
                {
                    var json = value.GetObject();
                    entries.Add(new CacheEntry
                    {
                        ItemId = json.GetNamedString("id"),
                        FolderName = json.GetNamedString("folder"),
                        FileName = json.GetNamedString("file"),
                        LastModified = json.GetNamedString("modified", string.Empty),
                        Size = (long)json.GetNamedNumber("size", 0),
                        LastUsed = (long)json.GetNamedNumber("used", 0)
                    });
                }
            }
            catch (Exception)
            {
                // An unreadable index cannot be trusted, so drop every cached copy and start over.
                entries.Clear();
                foreach (var item in await cacheFolder.GetItemsAsync())
                {
                    if (!_activeFolders.Contains(item.Name))
                    {
                        await TryDeleteAsync(item);
                    }
                }
            }
            return entries;
        }

        private static async Task SaveIndexAsync(StorageFolder cacheFolder, IEnumerable<CacheEntry> entries)
        {
            var array = new JsonArray();
            foreach (var entry in entries)
            {
                var json = new JsonObject();
                json.SetNamedValue("id", JsonValue.CreateStringValue(entry.ItemId));
                json.SetNamedValue("folder", JsonValue.CreateStringValue(entry.FolderName));
                json.SetNamedValue("file", JsonValue.CreateStringValue(entry.FileName));
                json.SetNamedValue("modified", JsonValue.CreateStringValue(entry.LastModified));
                json.SetNamedValue("size", JsonValue.CreateNumberValue(entry.Size));
                json.SetNamedValue("used", JsonValue.CreateNumberValue(entry.LastUsed));
                array.Add(json);
            }

            // Write to a temporary file and rename so an interrupted save never leaves a truncated index.
            var temporary = await cacheFolder.CreateFileAsync(
                IndexFileName + "." + Guid.NewGuid().ToString("N") + ".tmp", CreationCollisionOption.ReplaceExisting);
            try
            {
                await FileIO.WriteTextAsync(temporary, array.Stringify());
                await temporary.RenameAsync(IndexFileName, NameCollisionOption.ReplaceExisting);
            }
            catch
            {
                await TryDeleteAsync(temporary);
                throw;
            }
        }

        private sealed class CacheEntry
        {
            public string ItemId { get; set; }
            public string FolderName { get; set; }
            public string FileName { get; set; }
            public string LastModified { get; set; }
            public long Size { get; set; }
            public long LastUsed { get; set; }
        }
    }
}

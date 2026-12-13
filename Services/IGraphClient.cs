using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LiveDrive.Models;
using Windows.Storage;
#if BACKGROUND_TASK
using CameraUploadChunkResult = LiveDrive.BackgroundTasks.CameraUploadChunkResult;
using CameraUploadSessionState = LiveDrive.BackgroundTasks.CameraUploadSessionState;
#endif

namespace LiveDrive.Services
{
#if BACKGROUND_TASK
    internal interface IGraphClient
#else
    public interface IGraphClient
#endif
    {
        Task<IReadOnlyList<DriveItem>> GetChildrenAsync(string folderId, bool includeThumbnails = false);
        Task<DriveItem> GetItemAsync(string itemId);
        Task<bool> ItemExistsAsync(
            string parentId, string name, CancellationToken cancellationToken = default(CancellationToken));
        Task<long?> GetItemSizeAsync(
            string parentId, string name, CancellationToken cancellationToken = default(CancellationToken));
        Task<DriveItem> GetOrCreateRootFolderAsync(
            string name, CancellationToken cancellationToken = default(CancellationToken));
        Task<DriveItem> GetRootFolderAsync();
        Task<OneDriveQuota> GetQuotaAsync();
        Task<IReadOnlyList<DriveItem>> GetRecentAsync();
        Task<DriveItemPage> GetPhotoDeltaPageAsync(string nextLink, string folderId);
        Task<string> GetThumbnailUrlAsync(string itemId, string size, CancellationToken cancellationToken);
        Task<bool> DownloadThumbnailAsync(string thumbnailUrl, StorageFile destination, CancellationToken cancellationToken);
        Task<string> ReadAppFolderFileAsync(string fileName);
        Task WriteAppFolderFileAsync(string fileName, string content);
        Task<IReadOnlyList<DriveItem>> SearchAsync(string query);
        Task UploadAsync(string parentId, StorageFile file, IProgress<double> progress = null,
            bool renameOnConflict = false, bool failOnConflict = false,
            CancellationToken cancellationToken = default(CancellationToken));
        Task<CameraUploadChunkResult> UploadLargeFileChunkAsync(
            string parentId, StorageFile file, CameraUploadSessionState session,
            bool renameOnConflict, bool failOnConflict, CancellationToken cancellationToken,
            bool refreshSessionOffset = true);
        Task<CameraUploadSessionState> CreateFileUploadSessionAsync(
            string parentId, StorageFile file, bool failOnConflict, CancellationToken cancellationToken);
        Task CopyAsync(DriveItem item, string destinationFolderId);
        Task MoveAsync(DriveItem item, string destinationFolderId);
        Task DeleteAsync(DriveItem item);
        Task DownloadToAsync(DriveItem item, StorageFile destination, IProgress<double> progress = null,
            CancellationToken cancellationToken = default(CancellationToken));
        Task<string> CreateShareLinkAsync(DriveItem item);
    }
}

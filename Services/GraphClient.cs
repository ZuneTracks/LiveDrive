using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LiveDrive.Models;
using Windows.Data.Json;
using Windows.Storage;
#if BACKGROUND_TASK
using CameraUploadChunkResult = LiveDrive.BackgroundTasks.CameraUploadChunkResult;
using CameraUploadSessionState = LiveDrive.BackgroundTasks.CameraUploadSessionState;
#endif

namespace LiveDrive.Services
{
#if BACKGROUND_TASK
    internal sealed class GraphClient : IGraphClient
#else
    public sealed class GraphClient : IGraphClient
#endif
    {
        private const string GraphRoot = "https://graph.microsoft.com/v1.0";
        private readonly OAuthService _auth;
        private readonly HttpClient _http = new HttpClient();
        private bool _childThumbnailsUnsupported;

        public GraphClient(OAuthService auth)
        {
            _auth = auth;
        }

        public async Task<IReadOnlyList<DriveItem>> GetChildrenAsync(string folderId, bool includeThumbnails = false)
        {
            if (includeThumbnails && !_childThumbnailsUnsupported)
            {
                try
                {
                    return await GetChildrenPagesAsync(folderId, true);
                }
                catch (InvalidOperationException exception)
                    when (exception.Message.StartsWith("Graph request failed (400)", StringComparison.Ordinal))
                {
                    // Some drives reject thumbnail expansion on folder listings; fall back to icons only.
                    _childThumbnailsUnsupported = true;
                }
            }

            return await GetChildrenPagesAsync(folderId, false);
        }

        public async Task<DriveItem> GetItemAsync(string itemId)
        {
            return ReadItem(await GetJsonAsync("/me/drive/items/" + Uri.EscapeDataString(itemId) +
                "?$select=id,name,folder,file,size,createdDateTime,lastModifiedDateTime,parentReference,webUrl,@microsoft.graph.downloadUrl"));
        }

        private async Task<IReadOnlyList<DriveItem>> GetChildrenPagesAsync(string folderId, bool includeThumbnails)
        {
            var path = string.IsNullOrEmpty(folderId)
                ? "/me/drive/root/children"
                : "/me/drive/items/" + Uri.EscapeDataString(folderId) + "/children";
            var nextLink = path +
                "?$select=id,name,folder,file,size,createdDateTime,lastModifiedDateTime,parentReference,webUrl,@microsoft.graph.downloadUrl" +
                (includeThumbnails ? "&$expand=thumbnails" : string.Empty) +
                "&$orderby=name";
            var items = new List<DriveItem>();
            var itemIds = new HashSet<string>(StringComparer.Ordinal);
            while (!string.IsNullOrEmpty(nextLink))
            {
                var json = await GetJsonAsync(nextLink);
                foreach (var item in ReadItems(json))
                {
                    if (string.IsNullOrEmpty(item.Id) || itemIds.Add(item.Id))
                    {
                        items.Add(item);
                    }
                }
                nextLink = json.GetNamedString("@odata.nextLink", string.Empty);
            }
            return items;
        }

        public async Task<DriveItem> GetOrCreateRootFolderAsync(
            string name, CancellationToken cancellationToken = default(CancellationToken))
        {
            var itemPath = "/me/drive/root:/" + Uri.EscapeDataString(name) + "?$select=id,name,folder";
            using (var request = new HttpRequestMessage(HttpMethod.Get, itemPath))
            using (var response = await SendAsync(
                request, HttpCompletionOption.ResponseContentRead, true, cancellationToken))
            {
                if (response.StatusCode != HttpStatusCode.NotFound)
                {
                    var existing = JsonObject.Parse(await response.Content.ReadAsStringAsync());
                    if (existing.GetNamedObject("folder", null) == null)
                    {
                        throw new InvalidOperationException("A file named " + name + " already exists in OneDrive.");
                    }
                    return new DriveItem
                    {
                        Id = existing.GetNamedString("id"),
                        Name = existing.GetNamedString("name", name),
                        IsFolder = true
                    };
                }
            }

            var payload = new JsonObject();
            payload.SetNamedValue("name", JsonValue.CreateStringValue(name));
            payload.SetNamedValue("folder", new JsonObject());
            payload.SetNamedValue("@microsoft.graph.conflictBehavior", JsonValue.CreateStringValue("fail"));
            var createRequest = new HttpRequestMessage(HttpMethod.Post, "/me/drive/root/children")
            {
                Content = new StringContent(payload.Stringify(), Encoding.UTF8, "application/json")
            };
            JsonObject created;
            using (var response = await SendAsync(
                createRequest, HttpCompletionOption.ResponseContentRead, false, cancellationToken))
            {
                created = JsonObject.Parse(await response.Content.ReadAsStringAsync());
            }
            return new DriveItem
            {
                Id = created.GetNamedString("id"),
                Name = created.GetNamedString("name", name),
                IsFolder = true
            };
        }

        public async Task<DriveItem> GetRootFolderAsync()
        {
            var root = await GetJsonAsync("/me/drive/root?$select=id,name,folder");
            return new DriveItem
            {
                Id = root.GetNamedString("id"),
                Name = root.GetNamedString("name", "OneDrive"),
                IsFolder = true
            };
        }

        public async Task<OneDriveQuota> GetQuotaAsync()
        {
            var drive = await GetJsonAsync("/me/drive?$select=quota");
            var quota = drive.GetNamedObject("quota", null);
            return new OneDriveQuota
            {
                Used = quota == null ? 0 : (long)quota.GetNamedNumber("used", 0),
                Total = quota == null ? 0 : (long)quota.GetNamedNumber("total", 0)
            };
        }

        public async Task<IReadOnlyList<DriveItem>> GetRecentAsync()
        {
            return ReadItems(await GetJsonAsync("/me/drive/recent?$select=id,name,file,folder,size,createdDateTime,lastModifiedDateTime,parentReference"));
        }

        public async Task<DriveItemPage> GetPhotoDeltaPageAsync(string nextLink, string folderId)
        {
            const string fields = "$select=id,name,folder,file,photo,size,createdDateTime,lastModifiedDateTime,parentReference,deleted&$top=100";
            var path = string.IsNullOrEmpty(folderId)
                ? "/me/drive/root/delta?" + fields
                : "/me/drive/items/" + Uri.EscapeDataString(folderId) + "/delta?" + fields;
            var json = await GetJsonAsync(string.IsNullOrEmpty(nextLink) ? path : nextLink);
            return new DriveItemPage
            {
                Items = ReadItems(json),
                NextLink = json.GetNamedString("@odata.nextLink", string.Empty),
                DeltaLink = json.GetNamedString("@odata.deltaLink", string.Empty)
            };
        }

        public async Task<string> GetThumbnailUrlAsync(string itemId, string size, CancellationToken cancellationToken)
        {
            var thumbnailSize = size == "large" ? "large" : "medium";
            const int maximumAttempts = 3;
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Get,
                        "/me/drive/items/" + Uri.EscapeDataString(itemId) + "/thumbnails/0/" + thumbnailSize))
                    using (var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, true, cancellationToken))
                    {
                        if (response.StatusCode == HttpStatusCode.NotFound)
                        {
                            return string.Empty;
                        }

                        var json = JsonObject.Parse(await response.Content.ReadAsStringAsync());
                        return json.GetNamedString("url", string.Empty);
                    }
                }
                catch (Exception exception) when (IsTransientNetworkFailure(exception) && attempt < maximumAttempts)
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
                }
            }
        }

        public async Task<bool> DownloadThumbnailAsync(string thumbnailUrl, StorageFile destination, CancellationToken cancellationToken)
        {
            const int maximumAttempts = 3;
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    using (var response = await _http.GetAsync(thumbnailUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
                    {
                        if (response.StatusCode == HttpStatusCode.NotFound)
                        {
                            return false;
                        }
                        if (!response.IsSuccessStatusCode)
                        {
                            throw new InvalidOperationException("Thumbnail download failed (" + (int)response.StatusCode + ").");
                        }

                        using (var source = await response.Content.ReadAsStreamAsync())
                        using (var output = await destination.OpenStreamForWriteAsync())
                        {
                            output.SetLength(0);
                            await source.CopyToAsync(output);
                        }
                        return true;
                    }
                }
                catch (Exception exception) when (IsTransientNetworkFailure(exception) && attempt < maximumAttempts)
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
                }
            }
        }

        public async Task<string> ReadAppFolderFileAsync(string fileName)
            {
                var request = new HttpRequestMessage(HttpMethod.Get, GraphRoot + GetAppFolderFilePath(fileName));
                var token = await _auth.GetAccessTokenAsync();
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
                using (var response = await _http.SendAsync(request))
                {
                    if (response.StatusCode == HttpStatusCode.NotFound)
                    {
                        return null;
                    }
                    if (!response.IsSuccessStatusCode)
                    {
                        var error = await response.Content.ReadAsStringAsync();
                        throw new InvalidOperationException("Could not read album data (" + (int)response.StatusCode + "): " + error);
                    }
                    return await response.Content.ReadAsStringAsync();
                }
            }

            public async Task WriteAppFolderFileAsync(string fileName, string content)
            {
                var request = new HttpRequestMessage(HttpMethod.Put, GetAppFolderFilePath(fileName))
                {
                    Content = new StringContent(content, Encoding.UTF8, "application/json")
                };
                await SendAsync(request);
            }

            public async Task<IReadOnlyList<DriveItem>> SearchAsync(string query)
        {
            var escapedQuery = Uri.EscapeDataString(query.Replace("'", "''"));
            var path = "/me/drive/root/search(q='" + escapedQuery + "')?$select=id,name,folder,file,size,            createdDateTime,lastModifiedDateTime,parentReference,webUrl,@microsoft.graph.downloadUrl";
            return ReadItems(await GetJsonAsync(path));
        }

        public async Task UploadAsync(string parentId, StorageFile file, IProgress<double> progress = null,
            bool renameOnConflict = false, bool failOnConflict = false,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(0);
            var properties = await file.GetBasicPropertiesAsync();
            if (properties.Size > 4 * 1024 * 1024)
            {
                var session = new CameraUploadSessionState();
                while (true)
                {
                    var result = await UploadLargeFileChunkAsync(
                        parentId, file, session, renameOnConflict, failOnConflict, cancellationToken);
                    if (result.IsComplete)
                    {
                        progress?.Report(1);
                        return;
                    }
                    session = result.Session;
                    progress?.Report((double)session.NextOffset / properties.Size);
                }
            }

            var target = string.IsNullOrEmpty(parentId)
                ? "/me/drive/root:/" + Uri.EscapeDataString(file.Name) + ":/content"
                : "/me/drive/items/" + Uri.EscapeDataString(parentId) + ":/" + Uri.EscapeDataString(file.Name) + ":/content";
            if (renameOnConflict || failOnConflict)
            {
                target += "?@microsoft.graph.conflictBehavior=" + (renameOnConflict ? "rename" : "fail");
            }
            using (var request = new HttpRequestMessage(HttpMethod.Put, GraphRoot + target)
            {
                Content = new StreamContent(await file.OpenStreamForReadAsync())
            })
            {
                request.Content.Headers.ContentType = new MediaTypeHeaderValue(file.ContentType ?? "application/octet-stream");
                using (var response = await SendAsync(
                    request, HttpCompletionOption.ResponseContentRead, false, cancellationToken))
                {
                }
            }
            progress?.Report(1);
        }

        public async Task CopyAsync(DriveItem item, string destinationFolderId)
        {
            var payload = CreateParentReferencePayload(destinationFolderId);
            payload.SetNamedValue("@microsoft.graph.conflictBehavior", JsonValue.CreateStringValue("rename"));
            using (var request = new HttpRequestMessage(HttpMethod.Post,
                "/me/drive/items/" + Uri.EscapeDataString(item.Id) + "/copy")
            {
                Content = new StringContent(payload.Stringify(), Encoding.UTF8, "application/json")
            })
            using (var response = await SendAsync(request))
            {
            }
        }

        public async Task MoveAsync(DriveItem item, string destinationFolderId)
        {
            var payload = CreateParentReferencePayload(destinationFolderId);
            var destinationName = await GetAvailableDestinationNameAsync(destinationFolderId, item.Name);
            if (!string.Equals(destinationName, item.Name, StringComparison.Ordinal))
            {
                payload.SetNamedValue("name", JsonValue.CreateStringValue(destinationName));
            }
            using (var request = new HttpRequestMessage(new HttpMethod("PATCH"),
                "/me/drive/items/" + Uri.EscapeDataString(item.Id))
            {
                Content = new StringContent(payload.Stringify(), Encoding.UTF8, "application/json")
            })
            using (var response = await SendAsync(request))
            {
            }
        }

        public async Task DeleteAsync(DriveItem item)
        {
            using (var request = new HttpRequestMessage(HttpMethod.Delete,
                "/me/drive/items/" + Uri.EscapeDataString(item.Id)))
            using (var response = await SendAsync(request))
            {
            }
        }

        public async Task<CameraUploadChunkResult> UploadLargeFileChunkAsync(
            string parentId, StorageFile file, CameraUploadSessionState session,
            bool renameOnConflict, bool failOnConflict, CancellationToken cancellationToken,
            bool refreshSessionOffset = true)
        {
            var properties = await file.GetBasicPropertiesAsync();
            if (properties.Size <= 4 * 1024 * 1024)
            {
                throw new InvalidOperationException("Resumable upload sessions are only used for files larger than 4 MB.");
            }

            var modified = properties.DateModified.ToString("o");
            if (!CanResumeUploadSession(session, parentId, file.Path, properties.Size, modified) ||
                (refreshSessionOffset && !await TryRefreshUploadSessionOffsetAsync(session, cancellationToken)))
            {
                session = await CreateUploadSessionAsync(
                    parentId, file, properties.Size, modified, renameOnConflict, failOnConflict, cancellationToken);
            }

            // Graph requires multiples of 320 KiB; larger chunks cut round trips on Mobile networks.
            const int chunkSize = 4 * 320 * 1024;
            using (var stream = await file.OpenStreamForReadAsync())
            {
                stream.Seek(session.NextOffset, SeekOrigin.Begin);
                var remaining = properties.Size - (ulong)session.NextOffset;
                var buffer = new byte[(int)Math.Min((ulong)chunkSize, remaining)];
                var read = await stream.ReadAsync(buffer, 0, buffer.Length);
                if (read == 0)
                {
                    throw new InvalidOperationException("The Camera Roll file ended before its upload session completed.");
                }

                cancellationToken.ThrowIfCancellationRequested();
                using (var content = new ByteArrayContent(buffer, 0, read))
                using (var request = new HttpRequestMessage(HttpMethod.Put, session.UploadUrl) { Content = content })
                {
                    content.Headers.Add("Content-Range", "bytes " + session.NextOffset + "-" +
                        (session.NextOffset + read - 1) + "/" + properties.Size);
                    using (var response = await _http.SendAsync(request, cancellationToken))
                    {
                        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.Accepted)
                        {
                            var error = await response.Content.ReadAsStringAsync();
                            throw new InvalidOperationException("Upload failed (" + (int)response.StatusCode + "): " + error);
                        }

                        if (response.StatusCode != HttpStatusCode.Accepted)
                        {
                            return new CameraUploadChunkResult { IsComplete = true };
                        }

                        session.NextOffset = GetNextExpectedOffset(
                            JsonObject.Parse(await response.Content.ReadAsStringAsync()), session.NextOffset + read);
                        return new CameraUploadChunkResult { Session = session, IsComplete = false };
                    }
                }
            }
        }

        public async Task<CameraUploadSessionState> CreateFileUploadSessionAsync(
            string parentId, StorageFile file, bool failOnConflict, CancellationToken cancellationToken)
        {
            var properties = await file.GetBasicPropertiesAsync();
            return await CreateUploadSessionAsync(
                parentId, file, properties.Size, properties.DateModified.ToString("o"),
                false, failOnConflict, cancellationToken);
        }

        private async Task<CameraUploadSessionState> CreateUploadSessionAsync(
            string parentId, StorageFile file, ulong size, string modified,
            bool renameOnConflict, bool failOnConflict, CancellationToken cancellationToken)
        {
            var target = string.IsNullOrEmpty(parentId)
                ? "/me/drive/root:/" + Uri.EscapeDataString(file.Name) + ":/createUploadSession"
                : "/me/drive/items/" + Uri.EscapeDataString(parentId) + ":/" + Uri.EscapeDataString(file.Name) + ":/createUploadSession";
            var request = new HttpRequestMessage(HttpMethod.Post, target)
            {
                Content = new StringContent(
                    "{\"item\":{\"@microsoft.graph.conflictBehavior\":\"" +
                    (renameOnConflict ? "rename" : failOnConflict ? "fail" : "replace") + "\"}}",
                    Encoding.UTF8, "application/json")
            };
            using (var response = await SendAsync(request, HttpCompletionOption.ResponseContentRead, false, cancellationToken))
            {
                var json = JsonObject.Parse(await response.Content.ReadAsStringAsync());
                var uploadUrl = json.GetNamedString("uploadUrl", string.Empty);
                if (string.IsNullOrEmpty(uploadUrl))
                {
                    throw new InvalidOperationException("Microsoft Graph did not return an upload session.");
                }
                return new CameraUploadSessionState
                {
                    FilePath = file.Path,
                    DestinationFolderId = parentId,
                    FileSize = size,
                    FileModifiedUtc = modified,
                    UploadUrl = uploadUrl,
                    NextOffset = 0
                };
            }
        }

        private async Task<bool> TryRefreshUploadSessionOffsetAsync(
            CameraUploadSessionState session, CancellationToken cancellationToken)
        {
            using (var response = await _http.GetAsync(session.UploadUrl, cancellationToken))
            {
                if (response.StatusCode == HttpStatusCode.NotFound || response.StatusCode == HttpStatusCode.Gone)
                {
                    return false;
                }
                if (!response.IsSuccessStatusCode)
                {
                    var error = await response.Content.ReadAsStringAsync();
                    throw new InvalidOperationException("Could not resume upload (" + (int)response.StatusCode + "): " + error);
                }
                session.NextOffset = GetNextExpectedOffset(
                    JsonObject.Parse(await response.Content.ReadAsStringAsync()), session.NextOffset);
                return true;
            }
        }

        private static bool CanResumeUploadSession(
            CameraUploadSessionState session, string parentId, string path, ulong size, string modified)
        {
            return session != null && !string.IsNullOrEmpty(session.UploadUrl) &&
                string.Equals(session.DestinationFolderId, parentId, StringComparison.Ordinal) &&
                string.Equals(session.FilePath, path, StringComparison.OrdinalIgnoreCase) &&
                session.FileSize == size && string.Equals(session.FileModifiedUtc, modified, StringComparison.Ordinal);
        }

        private static long GetNextExpectedOffset(JsonObject json, long fallback)
        {
            var ranges = json.GetNamedArray("nextExpectedRanges", null);
            if (ranges == null || ranges.Count == 0)
            {
                return fallback;
            }

            var range = ranges[0].GetString();
            var separator = range.IndexOf('-');
            long offset;
            return separator >= 0 && long.TryParse(range.Substring(0, separator), out offset)
                ? offset
                : fallback;
        }

        private static JsonObject CreateParentReferencePayload(string destinationFolderId)
        {
            var parentReference = new JsonObject();
            parentReference.SetNamedValue("id", JsonValue.CreateStringValue(destinationFolderId));
            var payload = new JsonObject();
            payload.SetNamedValue("parentReference", parentReference);
            return payload;
        }

        private async Task<string> GetAvailableDestinationNameAsync(string parentId, string name)
        {
            if (!await ItemExistsAsync(parentId, name))
            {
                return name;
            }

            var extension = Path.GetExtension(name);
            var nameWithoutExtension = string.IsNullOrEmpty(extension)
                ? name
                : name.Substring(0, name.Length - extension.Length);
            for (var suffix = 1; ; suffix++)
            {
                var candidate = nameWithoutExtension + " (" + suffix + ")" + extension;
                if (!await ItemExistsAsync(parentId, candidate))
                {
                    return candidate;
                }
            }
        }

        public async Task<bool> ItemExistsAsync(
            string parentId, string name, CancellationToken cancellationToken = default(CancellationToken))
        {
            var path = "/me/drive/items/" + Uri.EscapeDataString(parentId) + ":/" +
                Uri.EscapeDataString(name) + "?$select=id";
            using (var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, path),
                HttpCompletionOption.ResponseContentRead, true, cancellationToken))
            {
                return response.StatusCode != HttpStatusCode.NotFound;
            }
        }

        public async Task<long?> GetItemSizeAsync(
            string parentId, string name, CancellationToken cancellationToken = default(CancellationToken))
        {
            var path = "/me/drive/items/" + Uri.EscapeDataString(parentId) + ":/" +
                Uri.EscapeDataString(name) + "?$select=id,size";
            using (var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get, path),
                HttpCompletionOption.ResponseContentRead, true, cancellationToken))
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return null;
                }
                var json = JsonObject.Parse(await response.Content.ReadAsStringAsync());
                return (long)json.GetNamedNumber("size", 0);
            }
        }

        public async Task DownloadToAsync(DriveItem item, StorageFile destination, IProgress<double> progress = null,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            using (var response = await SendAsync(new HttpRequestMessage(HttpMethod.Get,
                "/me/drive/items/" + Uri.EscapeDataString(item.Id) + "/content"), HttpCompletionOption.ResponseHeadersRead,
                false, cancellationToken))
            using (var source = await response.Content.ReadAsStreamAsync())
            using (var destinationStream = await destination.OpenStreamForWriteAsync())
            {
                destinationStream.SetLength(0);
                var total = response.Content.Headers.ContentLength ?? item.Size;
                var buffer = new byte[81920];
                long written = 0;
                var reportedPercent = -1;
                int read;
                while ((read = await source.ReadAsync(buffer, 0, buffer.Length, cancellationToken)) > 0)
                {
                    await destinationStream.WriteAsync(buffer, 0, read, cancellationToken);
                    written += read;
                    if (progress != null && total > 0)
                    {
                        var percent = (int)Math.Min(100, written * 100 / total);
                        if (percent != reportedPercent)
                        {
                            reportedPercent = percent;
                            progress.Report(percent / 100.0);
                        }
                    }
                }
            }
        }

        public async Task<string> CreateShareLinkAsync(DriveItem item)
        {
            var request = new HttpRequestMessage(HttpMethod.Post,
                "/me/drive/items/" + Uri.EscapeDataString(item.Id) + "/createLink")
            {
                Content = new StringContent("{\"type\":\"view\",\"scope\":\"anonymous\"}", Encoding.UTF8, "application/json")
            };
            var json = await SendJsonAsync(request);
            var link = json.GetNamedObject("link", null);
            return link == null ? string.Empty : link.GetNamedString("webUrl", string.Empty);
        }

        private async Task<JsonObject> GetJsonAsync(string path)
        {
            const int maximumAttempts = 3;
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Get, path))
                    {
                        return await SendJsonAsync(request);
                    }
                }
                catch (Exception exception) when (IsTransientNetworkFailure(exception) && attempt < maximumAttempts)
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt));
                }
            }
        }

        private async Task<JsonObject> SendJsonAsync(HttpRequestMessage request)
        {
            using (var response = await SendAsync(request))
            {
                return JsonObject.Parse(await response.Content.ReadAsStringAsync());
            }
        }

        private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead, bool allowNotFound = false,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            var token = await _auth.GetAccessTokenAsync();
            {
                request.RequestUri = request.RequestUri.IsAbsoluteUri
                    ? request.RequestUri
                    : new Uri(GraphRoot + request.RequestUri.OriginalString);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
                var response = await _http.SendAsync(request, completion, cancellationToken);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    response.Dispose();
                    throw new InvalidOperationException("Your Microsoft sign-in is no longer valid. Sign in again.");
                }
                if (!response.IsSuccessStatusCode && !(allowNotFound && response.StatusCode == HttpStatusCode.NotFound))
                {
                    var error = await response.Content.ReadAsStringAsync();
                    response.Dispose();
                    throw new InvalidOperationException("Graph request failed (" + (int)response.StatusCode + "): " + error);
                }
                return response;
            }
        }

        private static bool IsTransientNetworkFailure(Exception exception)
        {
            const int ConnectionResetHResult = unchecked((int)0x80072EFF);
            return exception.HResult == ConnectionResetHResult ||
                exception is HttpRequestException ||
                string.Equals(exception.Message, "net_http_client_execution_error", StringComparison.OrdinalIgnoreCase) ||
                (exception.InnerException != null && IsTransientNetworkFailure(exception.InnerException));
        }

        private static IReadOnlyList<DriveItem> ReadItems(JsonObject json)
        {
            var items = new List<DriveItem>();
            var values = json.GetNamedArray("value", null);
            if (values == null)
            {
                return items;
            }

            foreach (var value in values)
            {
                items.Add(ReadItem(value.GetObject()));
            }
            return items;
        }

        private static DriveItem ReadItem(JsonObject entry)
        {
            var file = entry.GetNamedObject("file", null);
            var photo = entry.GetNamedObject("photo", null);
            var parentReference = entry.GetNamedObject("parentReference", null);
            var thumbnailUrl = string.Empty;
            var thumbnails = entry.GetNamedArray("thumbnails", null);
            if (thumbnails != null && thumbnails.Count > 0)
            {
                foreach (var thumbnail in thumbnails)
                {
                    var medium = thumbnail.GetObject().GetNamedObject("medium", null);
                    if (medium != null)
                    {
                        thumbnailUrl = medium.GetNamedString("url", string.Empty);
                    }
                    break;
                }
            }
            return new DriveItem
            {
                Id = entry.GetNamedString("id"),
                Name = entry.GetNamedString("name", "Unnamed item"),
                IsFolder = entry.GetNamedObject("folder", null) != null,
                Size = (long)entry.GetNamedNumber("size", 0),
                Created = entry.GetNamedString("createdDateTime", string.Empty),
                LastModified = entry.GetNamedString("lastModifiedDateTime", string.Empty),
                OneDriveLocation = parentReference == null ? string.Empty : parentReference.GetNamedString("path", string.Empty),
                DownloadUrl = entry.GetNamedString("@microsoft.graph.downloadUrl", string.Empty),
                WebUrl = entry.GetNamedString("webUrl", string.Empty),
                ThumbnailUrl = thumbnailUrl,
                MimeType = file == null ? string.Empty : file.GetNamedString("mimeType", string.Empty),
                DateTaken = photo == null ? string.Empty : photo.GetNamedString("takenDateTime", string.Empty),
                IsDeleted = entry.GetNamedObject("deleted", null) != null
            };
        }

        private static string GetAppFolderFilePath(string fileName)
        {
            return "/me/drive/special/approot:/" + Uri.EscapeDataString(fileName) + ":/content";
        }
    }
}

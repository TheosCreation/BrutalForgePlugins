using System.Runtime.InteropServices;
using System.Text;

namespace BrutalForge.EpicOnlineServices;

internal sealed unsafe partial class EpicClient
{
    private const uint TransferChunkBytes = 64 * 1024;
    private const int MaxFileNameBytes = 64;
    private const long MaxFileBytes = 200L * 1024 * 1024;

    private sealed class StorageApi(EpicClient client) : IEpicCloudStorage
    {
        public Task<IReadOnlyList<EpicCloudFile>> ListFiles()
        {
            var call = new Call<IReadOnlyList<EpicCloudFile>>(client, "cloud file list");
            client.WhenSignedIn(() =>
            {
                client.RequireEncryptionKey();
                client.Begin(call);
                var options = new Eos.QueryFileListOptions { ApiVersion = 2, LocalUserId = client.productUser };
                Eos.EOS_PlayerDataStorage_QueryFileList(client.storage, &options, call.ClientData, &OnQueryFileList);
            }, error => call.Completion.TrySetException(error));
            return call.Completion.Task;
        }

        public Task<byte[]?> ReadFile(string name)
        {
            ValidateName(name);
            var call = new Transfer<byte[]?>(client, "cloud read " + name);
            client.WhenSignedIn(() =>
            {
                client.RequireEncryptionKey();
                client.Begin(call);
                using var text = new NativeStrings();
                var options = new Eos.ReadFileOptions
                {
                    ApiVersion = 1, LocalUserId = client.productUser, Filename = text.Get(name),
                    ReadChunkLengthBytes = TransferChunkBytes, ReadFileDataCallback = &OnReadData
                };
                call.Request = Eos.EOS_PlayerDataStorage_ReadFile(client.storage, &options, call.ClientData, &OnReadComplete);
            }, error => call.Completion.TrySetException(error));
            return call.Completion.Task;
        }

        public Task WriteFile(string name, byte[] data)
        {
            ValidateName(name);
            ArgumentNullException.ThrowIfNull(data);
            if (data.LongLength > MaxFileBytes) throw new ArgumentException("Epic cloud files are limited to 200 MB.", nameof(data));
            var call = new Transfer<bool>(client, "cloud write " + name) { Data = data.ToArray() };
            client.WhenSignedIn(() =>
            {
                client.RequireEncryptionKey();
                client.Begin(call);
                using var text = new NativeStrings();
                var options = new Eos.WriteFileOptions
                {
                    ApiVersion = 1, LocalUserId = client.productUser, Filename = text.Get(name),
                    ChunkLengthBytes = TransferChunkBytes, WriteFileDataCallback = &OnWriteData
                };
                call.Request = Eos.EOS_PlayerDataStorage_WriteFile(client.storage, &options, call.ClientData, &OnWriteComplete);
            }, error => call.Completion.TrySetException(error));
            return call.Completion.Task;
        }

        public Task<bool> DeleteFile(string name)
        {
            ValidateName(name);
            var call = new Call<bool>(client, "cloud delete " + name);
            client.WhenSignedIn(() =>
            {
                client.RequireEncryptionKey();
                client.Begin(call);
                using var text = new NativeStrings();
                var options = new Eos.DeleteFileOptions { ApiVersion = 1, LocalUserId = client.productUser, Filename = text.Get(name) };
                Eos.EOS_PlayerDataStorage_DeleteFile(client.storage, &options, call.ClientData, &OnDeleteComplete);
            }, error => call.Completion.TrySetException(error));
            return call.Completion.Task;
        }
    }

    /// <summary>Throws when <paramref name="name"/> is not a valid cloud file name (1 to 64 UTF-8 bytes, no path separators).</summary>
    internal static void ValidateName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (Encoding.UTF8.GetByteCount(name) > MaxFileNameBytes || name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0 || name.Any(char.IsControl))
            throw new ArgumentException("Epic cloud file names are 1 to 64 bytes without path or wildcard characters.", nameof(name));
    }

    private void RequireEncryptionKey()
    {
        if (!EpicSettings.IsValidEncryptionKey(settings.EncryptionKey))
            throw new InvalidOperationException("Cloud saves need a 64-character hexadecimal encryption key in Player Settings > Epic Online Services.");
    }

    private sealed class Transfer<T>(EpicClient owner, string operation) : Call(owner, operation)
    {
        public readonly TaskCompletionSource<T> Completion = new();
        public readonly MemoryStream Received = new();
        public byte[] Data = [];
        public int Sent;
        public nint Request;
        public override void Cancel()
        {
            ReleaseRequest();
            Completion.TrySetCanceled();
        }
        public override void Fail(Exception error) => Completion.TrySetException(error);
        public void ReleaseRequest()
        {
            if (Request == 0) return;
            Eos.EOS_PlayerDataStorageFileTransferRequest_Release(Request);
            Request = 0;
        }
    }

    [UnmanagedCallersOnly]
    private static void OnQueryFileList(Eos.QueryFileListCallbackInfo* info)
    {
        try
        {
            var call = End<IReadOnlyList<EpicCloudFile>>(info->ClientData);
            if (call == null) return;
            if (info->ResultCode == Eos.Result.NotFound) { call.Completion.TrySetResult([]); return; }
            if (info->ResultCode != Eos.Result.Success) { call.Fail(info->ResultCode); return; }
            var client = call.Owner;
            var files = new List<EpicCloudFile>((int)info->FileCount);
            for (uint i = 0; i < info->FileCount; i++)
            {
                var copy = new Eos.CopyFileMetadataAtIndexOptions { ApiVersion = 1, LocalUserId = client.productUser, Index = i };
                Eos.FileMetadata* metadata;
                if (Eos.EOS_PlayerDataStorage_CopyFileMetadataAtIndex(client.storage, &copy, &metadata) != Eos.Result.Success) continue;
                try
                {
                    var modified = metadata->LastModifiedTime == Eos.TimeUndefined ? (DateTimeOffset?)null : DateTimeOffset.FromUnixTimeSeconds(metadata->LastModifiedTime);
                    files.Add(new(Eos.Text(metadata->Filename) ?? "", metadata->UnencryptedDataSizeBytes, modified));
                }
                finally { Eos.EOS_PlayerDataStorage_FileMetadata_Release(metadata); }
            }
            call.Completion.TrySetResult(files);
        }
        catch (Exception error) { Unexpected(error); }
    }

    [UnmanagedCallersOnly]
    private static Eos.ReadResult OnReadData(Eos.ReadFileDataCallbackInfo* info)
    {
        try
        {
            if (Peek<Transfer<byte[]?>>(info->ClientData) is not { } call) return Eos.ReadResult.CancelRequest;
            if (info->DataChunkLengthBytes > 0)
                call.Received.Write(new ReadOnlySpan<byte>(info->DataChunk, checked((int)info->DataChunkLengthBytes)));
            return Eos.ReadResult.ContinueReading;
        }
        catch (Exception error) { Unexpected(error); return Eos.ReadResult.FailRequest; }
    }

    [UnmanagedCallersOnly]
    private static void OnReadComplete(Eos.ReadFileCallbackInfo* info)
    {
        try
        {
            var call = EndCall<Transfer<byte[]?>>(info->ClientData);
            if (call == null) return;
            call.ReleaseRequest();
            if (info->ResultCode == Eos.Result.Success) call.Completion.TrySetResult(call.Received.ToArray());
            else if (info->ResultCode == Eos.Result.NotFound) call.Completion.TrySetResult(null);
            else call.Fail(info->ResultCode);
        }
        catch (Exception error) { Unexpected(error); }
    }

    [UnmanagedCallersOnly]
    private static Eos.WriteResult OnWriteData(Eos.WriteFileDataCallbackInfo* info, byte* buffer, uint* written)
    {
        try
        {
            *written = 0;
            if (Peek<Transfer<bool>>(info->ClientData) is not { } call) return Eos.WriteResult.CancelRequest;
            var count = (int)Math.Min(info->DataBufferLengthBytes, (uint)(call.Data.Length - call.Sent));
            call.Data.AsSpan(call.Sent, count).CopyTo(new Span<byte>(buffer, count));
            call.Sent += count;
            *written = (uint)count;
            return call.Sent >= call.Data.Length ? Eos.WriteResult.CompleteRequest : Eos.WriteResult.ContinueWriting;
        }
        catch (Exception error) { Unexpected(error); return Eos.WriteResult.FailRequest; }
    }

    [UnmanagedCallersOnly]
    private static void OnWriteComplete(Eos.WriteFileCallbackInfo* info)
    {
        try
        {
            var call = EndCall<Transfer<bool>>(info->ClientData);
            if (call == null) return;
            call.ReleaseRequest();
            if (info->ResultCode == Eos.Result.Success) call.Completion.TrySetResult(true);
            else call.Fail(info->ResultCode);
        }
        catch (Exception error) { Unexpected(error); }
    }

    [UnmanagedCallersOnly]
    private static void OnDeleteComplete(Eos.DeleteFileCallbackInfo* info)
    {
        try
        {
            var call = End<bool>(info->ClientData);
            if (call == null) return;
            if (info->ResultCode == Eos.Result.Success) call.Completion.TrySetResult(true);
            else if (info->ResultCode == Eos.Result.NotFound) call.Completion.TrySetResult(false);
            else call.Fail(info->ResultCode);
        }
        catch (Exception error) { Unexpected(error); }
    }
}

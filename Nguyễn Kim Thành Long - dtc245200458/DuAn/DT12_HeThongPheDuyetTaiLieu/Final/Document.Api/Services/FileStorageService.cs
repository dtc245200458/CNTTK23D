namespace Document.Api.Services;

public sealed class FileStorageService
{
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".png", ".jpg", ".jpeg", ".txt", ".csv"
    };

    private readonly string _uploadRoot;
    private readonly long _maxFileSizeBytes;

    public FileStorageService(IConfiguration configuration, IWebHostEnvironment env)
    {
        var configuredRoot = configuration["Storage:UploadRoot"] ?? "uploads";
        _uploadRoot = Path.IsPathRooted(configuredRoot)
            ? configuredRoot
            : Path.Combine(env.ContentRootPath, configuredRoot);

        _maxFileSizeBytes = long.TryParse(configuration["Storage:MaxFileSizeBytes"], out var maxBytes)
            ? maxBytes
            : 10 * 1024 * 1024;

        Directory.CreateDirectory(_uploadRoot);
    }

    public async Task<(string StoredFileName, string SafeOriginalName, string ContentType, long Size)> SaveAsync(
        IFormFile file,
        CancellationToken ct)
    {
        if (file is null || file.Length == 0)
        {
            throw new BusinessValidationException("Tệp đính kèm không được để trống.");
        }

        if (file.Length > _maxFileSizeBytes)
        {
            var maxMb = _maxFileSizeBytes / (1024.0 * 1024.0);
            throw new BusinessValidationException($"Kích thước tệp vượt quá giới hạn cho phép ({maxMb:0.#} MB).");
        }

        var safeOriginalName = Path.GetFileName(file.FileName);
        var ext = Path.GetExtension(safeOriginalName);
        if (string.IsNullOrWhiteSpace(ext) || !AllowedExtensions.Contains(ext))
        {
            throw new BusinessValidationException(
                $"Định dạng tệp '{ext}' không được hỗ trợ. Cho phép: {string.Join(", ", AllowedExtensions)}.");
        }

        var storedFileName = $"{Guid.NewGuid():N}{ext.ToLowerInvariant()}";
        var fullPath = GetSafeFullPath(storedFileName);

        await using var stream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await file.CopyToAsync(stream, ct);

        var contentType = string.IsNullOrWhiteSpace(file.ContentType)
            ? "application/octet-stream"
            : file.ContentType;

        return (storedFileName, safeOriginalName, contentType, file.Length);
    }

    public Stream OpenRead(string storedFileName)
    {
        var fullPath = GetSafeFullPath(storedFileName);
        if (!File.Exists(fullPath))
        {
            throw new ResourceNotFoundException("Không tìm thấy tệp đính kèm trên ổ đĩa.");
        }

        return new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    public void DeleteIfExists(string storedFileName)
    {
        var fullPath = GetSafeFullPath(storedFileName);
        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
        }
    }

    private string GetSafeFullPath(string storedFileName)
    {
        var fileNameOnly = Path.GetFileName(storedFileName);
        var fullPath = Path.GetFullPath(Path.Combine(_uploadRoot, fileNameOnly));
        var rootFullPath = Path.GetFullPath(_uploadRoot);

        if (!fullPath.StartsWith(rootFullPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessValidationException("Đường dẫn tệp không hợp lệ.");
        }

        return fullPath;
    }
}

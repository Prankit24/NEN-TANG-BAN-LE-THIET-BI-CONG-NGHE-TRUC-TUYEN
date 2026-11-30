using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EMua.Services;

public sealed record UploadedReviewImage(
    string PublicUrl,
    string ThumbnailUrl,
    string StorageKey
);

public interface IReviewImageStorageService
{
    /// <summary>Validate batch trước khi upload. Trả về null nếu hợp lệ, chuỗi lỗi nếu không hợp lệ.</summary>
    Task<string?> ValidateBatchAsync(IReadOnlyCollection<IFormFile> files);
    Task<List<UploadedReviewImage>> UploadBatchAsync(IReadOnlyCollection<IFormFile> files);
    Task DeleteAsync(string? storageKey, string? publicUrl = null);
    Task CleanupBatchAsync(IEnumerable<UploadedReviewImage> uploaded);
    Task CleanupBatchAsync(IEnumerable<string> storageKeys);
}

public class ReviewImageStorageService : IReviewImageStorageService
{
    public const int MaxImagesPerReview = 5;
    public const long MaxFileSizeBytes = 5 * 1024 * 1024; // 5 MB
    public const int MinPixelSize = 10;
    public const int MaxPixelSize = 8192;

    private static readonly HashSet<string> AllowedMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg",
        "image/jpg",
        "image/png",
        "image/webp"
    };

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg",
        ".jpeg",
        ".png",
        ".webp"
    };

    private readonly IConfiguration _config;
    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<ReviewImageStorageService> _logger;
    private readonly HttpClient _httpClient;

    public ReviewImageStorageService(
        IConfiguration config,
        IWebHostEnvironment environment,
        ILogger<ReviewImageStorageService> logger,
        IHttpClientFactory httpClientFactory)
    {
        _config = config;
        _environment = environment;
        _logger = logger;
        _httpClient = httpClientFactory.CreateClient();
    }

    public async Task<List<UploadedReviewImage>> UploadBatchAsync(IReadOnlyCollection<IFormFile> files)
    {
        var validFiles = files?.Where(f => f != null && f.Length > 0).ToList() ?? new List<IFormFile>();
        if (validFiles.Count == 0)
            return new List<UploadedReviewImage>();

        if (validFiles.Count > MaxImagesPerReview)
            throw new ArgumentException($"Mỗi đánh giá chỉ được đính kèm tối đa {MaxImagesPerReview} hình ảnh.");

        var uploaded = new List<UploadedReviewImage>();
        try
        {
            foreach (var file in validFiles)
            {
                var item = await UploadSingleAsync(file);
                uploaded.Add(item);
            }
            return uploaded;
        }
        catch
        {
            // Nếu 1 ảnh thất bại, dọn dẹp ngay các ảnh đã upload trong batch
            await CleanupBatchAsync(uploaded);
            throw;
        }
    }

    private async Task<UploadedReviewImage> UploadSingleAsync(IFormFile file)
    {
        if (file.Length <= 0 || file.Length > MaxFileSizeBytes)
            throw new ArgumentException($"Ảnh \"{file.FileName}\" phải có dung lượng từ 1 byte đến tối đa 5 MB.");

        var ext = Path.GetExtension(file.FileName)?.ToLowerInvariant() ?? "";
        if (!AllowedExtensions.Contains(ext))
            throw new ArgumentException($"Định dạng file \"{file.FileName}\" không được hỗ trợ. Chỉ chấp nhận JPG, JPEG, PNG hoặc WebP.");

        if (!string.IsNullOrWhiteSpace(file.ContentType) && !AllowedMimeTypes.Contains(file.ContentType.Trim()))
            throw new ArgumentException($"MIME Type \"{file.ContentType}\" không hợp lệ. Chỉ chấp nhận ảnh JPG, PNG hoặc WebP.");

        byte[] rawBytes;
        await using (var ms = new MemoryStream((int)file.Length))
        {
            await file.CopyToAsync(ms);
            rawBytes = ms.ToArray();
        }

        // Kiểm tra Magic Bytes thực tế
        var detected = DetectImageFormatAndDimensions(rawBytes);
        if (detected == null)
            throw new ArgumentException($"File \"{file.FileName}\" không phải hình ảnh hợp lệ hoặc bị hỏng.");

        var (formatExt, mimeType, width, height) = detected.Value;
        if (width < MinPixelSize || height < MinPixelSize || width > MaxPixelSize || height > MaxPixelSize)
            throw new ArgumentException($"Kích thước ảnh \"{file.FileName}\" ({width}x{height}px) phải nằm trong khoảng {MinPixelSize}px – {MaxPixelSize}px.");

        // Loại bỏ metadata EXIF nhạy cảm nếu là JPEG
        var cleanBytes = formatExt == ".jpg" ? StripJpegExif(rawBytes) : rawBytes;

        var fileName = $"{Guid.NewGuid():N}{formatExt}";
        var storageKey = $"reviews/{fileName}";

        var supabaseUrl = (_config["Supabase:Url"] ?? "").Trim().TrimEnd('/');
        var supabaseKey = GetSupabaseKey();
        var bucket = (_config["Supabase:ReviewBucket"] ?? _config["Supabase:Bucket"] ?? "products").Trim();

        if (!string.IsNullOrEmpty(supabaseUrl) && !string.IsNullOrEmpty(supabaseKey))
        {
            var endpoint = $"{supabaseUrl}/storage/v1/object/{bucket}/{storageKey}";
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
            request.Headers.Add("Authorization", $"Bearer {supabaseKey}");
            request.Headers.Add("apikey", supabaseKey);
            request.Headers.Add("x-upsert", "false");

            using var content = new ByteArrayContent(cleanBytes);
            content.Headers.ContentType = new MediaTypeHeaderValue(mimeType);
            request.Content = content;

            var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync();
                _logger.LogError("Supabase Storage upload review image failed ({Status}): {Body}", response.StatusCode, body);
                throw new InvalidOperationException("Không thể tải ảnh lên hệ thống lưu trữ. Vui lòng thử lại sau.");
            }

            var publicUrl = $"{supabaseUrl}/storage/v1/object/public/{bucket}/{storageKey}";
            // Supabase Image Transformation hoặc URL trực tiếp cho thumbnail
            return new UploadedReviewImage(publicUrl, publicUrl, storageKey);
        }

        // Chỉ fallback lưu cục bộ tại Development; Production không fallback âm thầm sang wwwroot
        if (!_environment.IsDevelopment())
        {
            throw new InvalidOperationException("Hệ thống lưu trữ ảnh Supabase chưa được cấu hình cho môi trường Production.");
        }

        var webRoot = OrderEvidenceStorage.ResolveWebRoot(_environment.WebRootPath);
        var localDir = Path.Combine(webRoot, "uploads", "reviews");
        if (!Directory.Exists(localDir))
            Directory.CreateDirectory(localDir);

        var localPath = Path.Combine(localDir, fileName);
        await File.WriteAllBytesAsync(localPath, cleanBytes);

        var localUrl = $"/uploads/reviews/{fileName}";
        return new UploadedReviewImage(localUrl, localUrl, localUrl);
    }

    public async Task DeleteAsync(string? storageKey, string? publicUrl = null)
    {
        if (string.IsNullOrWhiteSpace(storageKey) && string.IsNullOrWhiteSpace(publicUrl))
            return;

        var supabaseUrl = (_config["Supabase:Url"] ?? "").Trim().TrimEnd('/');
        var supabaseKey = GetSupabaseKey();
        var bucket = (_config["Supabase:ReviewBucket"] ?? _config["Supabase:Bucket"] ?? "products").Trim();

        if (!string.IsNullOrEmpty(supabaseUrl) && !string.IsNullOrEmpty(supabaseKey) &&
            !string.IsNullOrWhiteSpace(storageKey) && storageKey.StartsWith("reviews/", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var deleteEndpoint = $"{supabaseUrl}/storage/v1/object/{bucket}/{storageKey.TrimStart('/')}";
                using var request = new HttpRequestMessage(HttpMethod.Delete, deleteEndpoint);
                request.Headers.Add("Authorization", $"Bearer {supabaseKey}");
                request.Headers.Add("apikey", supabaseKey);
                await _httpClient.SendAsync(request);
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể xóa ảnh đánh giá trên Supabase Storage: {Key}", storageKey);
            }
        }

        var localCandidate = !string.IsNullOrWhiteSpace(storageKey) && storageKey.StartsWith("/uploads/reviews/", StringComparison.OrdinalIgnoreCase)
            ? storageKey
            : publicUrl;

        if (!string.IsNullOrWhiteSpace(localCandidate) && localCandidate.StartsWith("/uploads/reviews/", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var webRoot = OrderEvidenceStorage.ResolveWebRoot(_environment.WebRootPath);
                var fullPath = Path.Combine(webRoot, localCandidate.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(fullPath))
                    File.Delete(fullPath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể xóa ảnh đánh giá cục bộ: {Path}", localCandidate);
            }
        }
    }

    public async Task CleanupBatchAsync(IEnumerable<UploadedReviewImage> uploaded)
    {
        foreach (var img in uploaded)
        {
            await DeleteAsync(img.StorageKey, img.PublicUrl);
        }
    }

    public async Task CleanupBatchAsync(IEnumerable<string> storageKeys)
    {
        foreach (var key in storageKeys)
        {
            await DeleteAsync(key);
        }
    }

    /// <summary>
    /// Validate batch files trước khi upload. Trả về null nếu ok, message lỗi nếu không hợp lệ.
    /// Chỉ validate metadata (count, size, extension, MIME) — không upload.
    /// </summary>
    public Task<string?> ValidateBatchAsync(IReadOnlyCollection<IFormFile> files)
    {
        var validFiles = files?.Where(f => f != null && f.Length > 0).ToList() ?? [];

        if (validFiles.Count > MaxImagesPerReview)
            return Task.FromResult<string?>($"Tối đa {MaxImagesPerReview} hình ảnh cho mỗi đánh giá.");

        foreach (var file in validFiles)
        {
            if (file.Length > MaxFileSizeBytes)
                return Task.FromResult<string?>($"Ảnh \"{file.FileName}\" vượt quá kích thước tối đa 5 MB.");

            var ext = Path.GetExtension(file.FileName)?.ToLowerInvariant() ?? "";
            if (!AllowedExtensions.Contains(ext))
                return Task.FromResult<string?>($"Định dạng \"{file.FileName}\" không hợp lệ. Chỉ chấp nhận JPG, JPEG, PNG, WebP.");

            if (!string.IsNullOrWhiteSpace(file.ContentType) && !AllowedMimeTypes.Contains(file.ContentType.Trim()))
                return Task.FromResult<string?>($"Loại file \"{file.FileName}\" không được chấp nhận.");
        }

        return Task.FromResult<string?>(null);
    }

    private string GetSupabaseKey() =>
        (_config["Supabase:Key"]
         ?? _config["Supabase:ServiceRoleKey"]
         ?? _config["Supabase:ApiKey"]
         ?? Environment.GetEnvironmentVariable("SUPABASE_KEY")
         ?? Environment.GetEnvironmentVariable("SUPABASE_SERVICE_ROLE_KEY")
         ?? Environment.GetEnvironmentVariable("SUPABASE_ANON_KEY")
         ?? "").Trim();

    /// <summary>
    /// Kiểm tra Magic Bytes và giải mã kích thước pixel (Width, Height) cho PNG, JPEG, WebP.
    /// </summary>
    private static (string Ext, string Mime, int Width, int Height)? DetectImageFormatAndDimensions(byte[] data)
    {
        if (data.Length < 12) return null;

        // 1. PNG: 89 50 4E 47 0D 0A 1A 0A + IHDR chunk (offset 16..23)
        if (data.Length >= 24 &&
            data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47 &&
            data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A &&
            data[12] == (byte)'I' && data[13] == (byte)'H' && data[14] == (byte)'D' && data[15] == (byte)'R')
        {
            int w = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16, 4));
            int h = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20, 4));
            if (w > 0 && h > 0)
                return (".png", "image/png", w, h);
            return null;
        }

        // 2. WebP: RIFF....WEBP
        if (data.Length >= 30 &&
            Encoding.ASCII.GetString(data, 0, 4) == "RIFF" &&
            Encoding.ASCII.GetString(data, 8, 4) == "WEBP")
        {
            var chunk = Encoding.ASCII.GetString(data, 12, 4);
            if (chunk == "VP8X" && data.Length >= 30)
            {
                int w = 1 + (data[24] | (data[25] << 8) | (data[26] << 16));
                int h = 1 + (data[27] | (data[28] << 8) | (data[29] << 16));
                return (".webp", "image/webp", w, h);
            }
            if (chunk == "VP8 " && data.Length >= 30 && data[23] == 0x9D && data[24] == 0x01 && data[25] == 0x2A)
            {
                int w = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(26, 2)) & 0x3FFF;
                int h = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(28, 2)) & 0x3FFF;
                return (".webp", "image/webp", w, h);
            }
            if (chunk == "VP8L" && data.Length >= 25 && data[20] == 0x2F)
            {
                uint bits = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(21, 4));
                int w = (int)(bits & 0x3FFF) + 1;
                int h = (int)((bits >> 14) & 0x3FFF) + 1;
                return (".webp", "image/webp", w, h);
            }
            return null;
        }

        // 3. JPEG: FF D8 FF ... quét SOF0/SOF1/SOF2
        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            int i = 2;
            while (i + 4 < data.Length)
            {
                if (data[i] != 0xFF) { i++; continue; }
                while (i < data.Length && data[i] == 0xFF) i++;
                if (i >= data.Length) break;

                byte marker = data[i++];
                if (marker == 0xD9 || marker == 0xDA) break; // EOI or SOS
                if (marker == 0x00 || (marker >= 0xD0 && marker <= 0xD7)) continue;

                if (i + 2 > data.Length) break;
                int segLen = (data[i] << 8) | data[i + 1];
                if (segLen < 2 || i + segLen > data.Length) break;

                if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB)
                {
                    if (segLen >= 7)
                    {
                        int h = (data[i + 3] << 8) | data[i + 4];
                        int w = (data[i + 5] << 8) | data[i + 6];
                        if (w > 0 && h > 0)
                            return (".jpg", "image/jpeg", w, h);
                    }
                    return null;
                }

                i += segLen;
            }
        }

        return null;
    }

    /// <summary>
    /// Loại bỏ các segment EXIF / APP1-APP15 / COM khỏi JPEG để bảo vệ quyền riêng tư.
    /// </summary>
    private static byte[] StripJpegExif(byte[] jpeg)
    {
        try
        {
            using var output = new MemoryStream(jpeg.Length);
            output.WriteByte(0xFF);
            output.WriteByte(0xD8);

            int i = 2;
            while (i + 1 < jpeg.Length)
            {
                if (jpeg[i] != 0xFF) return jpeg;
                int markerStart = i;
                while (i < jpeg.Length && jpeg[i] == 0xFF) i++;
                if (i >= jpeg.Length) break;

                byte marker = jpeg[i++];
                if (marker == 0xDA) // SOS -> ghi phần còn lại
                {
                    output.Write(jpeg, markerStart, jpeg.Length - markerStart);
                    return output.ToArray();
                }
                if (marker == 0xD9)
                {
                    output.WriteByte(0xFF);
                    output.WriteByte(0xD9);
                    return output.ToArray();
                }

                if (i + 2 > jpeg.Length) return jpeg;
                int segLen = (jpeg[i] << 8) | jpeg[i + 1];
                if (segLen < 2 || i + segLen > jpeg.Length) return jpeg;

                // Bỏ qua APP1..APP15 (0xE1..0xEF, chứa EXIF/XMP/IPTC) và COM (0xFE)
                bool strip = (marker >= 0xE1 && marker <= 0xEF) || marker == 0xFE;
                if (!strip)
                {
                    output.Write(jpeg, markerStart, (i - markerStart) + segLen);
                }

                i += segLen;
            }

            return output.Length > 2 ? output.ToArray() : jpeg;
        }
        catch
        {
            return jpeg;
        }
    }
}

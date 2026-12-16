using CloudinaryDotNet;
using CloudinaryDotNet.Actions;

namespace Presentation.Services;

public sealed class ImageStorageService(
    IWebHostEnvironment environment,
    IConfiguration configuration,
    ILogger<ImageStorageService> logger)
{
    private readonly Cloudinary? _cloudinary = CreateCloudinary(configuration);

    public Task<string?> UploadAvatarAsync(IFormFile image) => UploadAsync(image, "profiles");

    public Task<string?> UploadEventCoverAsync(IFormFile image) => UploadAsync(image, "events");

    private async Task<string?> UploadAsync(IFormFile image, string folder)
    {
        if (image.Length == 0)
            return null;

        var originalFileName = Path.GetFileName(image.FileName);
        if (_cloudinary is { } cloudinary)
            return await UploadToCloudinaryAsync(cloudinary, image, originalFileName, $"rodda/{folder}");

        var uploadFolder = Path.Combine(environment.WebRootPath, "uploads", folder);
        Directory.CreateDirectory(uploadFolder);

        var fileName = $"{Guid.NewGuid()}_{originalFileName}";
        await using var stream = new FileStream(Path.Combine(uploadFolder, fileName), FileMode.CreateNew);
        await image.CopyToAsync(stream);

        return $"/uploads/{folder}/{fileName}";
    }

    private async Task<string?> UploadToCloudinaryAsync(Cloudinary cloudinary, IFormFile image, string fileName, string folder)
    {
        using var file = new FileDescription(fileName, image.OpenReadStream());
        var parameters = new ImageUploadParams { File = file, Folder = folder };

        try
        {
            var uploadResult = await cloudinary.UploadAsync(parameters);
            if (uploadResult.Error is null && uploadResult.SecureUrl is { IsAbsoluteUri: true, Scheme: "https" })
                return uploadResult.SecureUrl.ToString();

            logger.LogWarning("Cloudinary did not return a secure image URL for {Folder} (status {StatusCode}).",
                folder, uploadResult.StatusCode);
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Could not reach Cloudinary to upload an image to {Folder}.", folder);
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("The Cloudinary image upload to {Folder} timed out.", folder);
        }

        // A configured backend failure must not write new files to ephemeral production storage.
        return null;
    }

    private static Cloudinary? CreateCloudinary(IConfiguration configuration)
    {
        var cloudName = configuration["Cloudinary:CloudName"];
        var apiKey = configuration["Cloudinary:ApiKey"];
        var apiSecret = configuration["Cloudinary:ApiSecret"];

        if (string.IsNullOrWhiteSpace(cloudName) ||
            string.IsNullOrWhiteSpace(apiKey) ||
            string.IsNullOrWhiteSpace(apiSecret))
            return null;

        var cloudinary = new Cloudinary(new Account(cloudName.Trim(), apiKey.Trim(), apiSecret.Trim()));
        cloudinary.Api.Secure = true;
        return cloudinary;
    }
}

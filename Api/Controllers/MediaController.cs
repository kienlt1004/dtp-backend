using Api.Media;
using Application.Common;
using Application.Contracts.Cloudinary;
using Application.Dtos;
using Domain.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Api.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize(Policy = ApplicationConst.AuthenticatedUser)]
public class MediaController(
    ICloudinaryService cloudinaryService,
    IOptions<MediaOptions> mediaOptions,
    ILogger<MediaController> logger) : BaseController
{
    [HttpPost]
     public async Task<IActionResult> UploadMedia([FromForm] List<IFormFile> files, [FromForm] List<ImageType> types, [FromForm] List<ResourceType> resourceType)
     {
         try
         {
             if (files == null || files.Count == 0)
                 return UnprocessableEntity(new { error = "No files received." });

             if (types.Count != files.Count)
                 return UnprocessableEntity(new { error = "Number of files and types must match." });

             // Older clients leave this out for images
             if (resourceType.Count != 0 && resourceType.Count != files.Count)
                 return UnprocessableEntity(new { error = "Number of files and resource types must match." });

             var options = mediaOptions.Value;
             if (files.Count > options.MaxFiles)
                 return UnprocessableEntity(new { error = $"At most {options.MaxFiles} files can be uploaded at once." });

             if (types.Any(type => !Enum.IsDefined(type) || type == ImageType.Otp))
                 return UnprocessableEntity(new { error = "File type is not valid." });

             // Every file is checked before the first one is uploaded
             var fileDtos = new List<FileUploadDto>();
             for (var index = 0; index < files.Count; index++)
             {
                 var file = files[index];
                 if (await MediaSignature.DetectAsync(file) is not { } media)
                     return UnprocessableEntity(new { error = "Only image and video files are allowed." });

                 if (resourceType.Count != 0 && resourceType[index] != media.Type)
                     return UnprocessableEntity(new { error = "A file does not match its resource type." });

                 var maxBytes = media.Type == ResourceType.Image ? options.MaxImageBytes : options.MaxVideoBytes;
                 if (file.Length > maxBytes)
                     return UnprocessableEntity(new { error = $"A file is larger than {maxBytes} bytes." });

                 fileDtos.Add(new FileUploadDto
                 {
                     File = file,
                     FileName = $"{Guid.NewGuid():N}{media.Extension}",
                     Type = types[index],
                     ResourceType = media.Type
                 });
             }

             var uploadedUrls = await cloudinaryService.UploadMediaAsync(fileDtos);
             return Ok(new { urls = uploadedUrls });
         }
         catch (Exception ex)
         {
             var traceId = ExceptionExtensions.CurrentTraceId ?? HttpContext.TraceIdentifier;
             logger.LogError(ex, "Media upload failed, trace {TraceId}", traceId);
             return StatusCode(StatusCodes.Status500InternalServerError,
                 new { error = ExceptionExtensions.GenericMessage, traceId });
         }
     }
}


using Moq;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Services;
using HudhudNestApi.Application.Services.Interfaces;
using HudhudNestApi.Application.Services.Queries.GetServiceRequestDocuments;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.Services.Enums;

namespace HudhudNestApi.Application.Tests.Services;

/// <summary>
/// Platform audit 2026-11-18, HN-04: a private service-request document is listed with a fresh,
/// expiring signed URL after the access check; an older public upload keeps its stored URL.
/// </summary>
public sealed class ServiceDocumentPrivateAccessTests
{
    [Fact]
    public async Task Private_documents_are_listed_with_a_signed_url_and_public_ones_as_stored()
    {
        var requesterId = Guid.NewGuid();
        var provider = ServiceProvider.Create(Guid.NewGuid(), null, "مزوّد", null, null, null, DateTime.UtcNow);
        var request = ServiceRequest.Create(
            "SR-1", Guid.NewGuid(), requesterId, provider.Id, Guid.NewGuid(), ServiceCategory.Verification, null, DateTime.UtcNow);

        const string privateUrl = "https://res.cloudinary.com/demo/image/private/v1/svc/deed.png";
        const string publicUrl = "https://res.cloudinary.com/demo/image/upload/v1/svc/old.png";
        var privateDoc = ServiceRequestDocument.Create(request.Id, privateUrl, "svc/deed", "image/png", "deed.png", requesterId, DateTime.UtcNow);
        var publicDoc = ServiceRequestDocument.Create(request.Id, publicUrl, "svc/old", "image/png", "old.png", requesterId, DateTime.UtcNow.AddMinutes(-1));

        var requests = new Mock<IServiceRequestRepository>();
        requests.Setup(r => r.GetByIdAsync(request.Id, It.IsAny<CancellationToken>())).ReturnsAsync(request);
        var documents = new Mock<IServiceRequestDocumentRepository>();
        documents.Setup(d => d.GetByServiceRequestIdAsync(request.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync([privateDoc, publicDoc]);

        var storage = new Mock<IMediaStorageService>();
        storage.Setup(s => s.CreatePrivateDownloadUrl(privateUrl, "svc/deed", ServiceDocumentAccess.DownloadUrlLifetime))
            .Returns("https://api.cloudinary.com/signed");
        storage.Setup(s => s.CreatePrivateDownloadUrl(publicUrl, It.IsAny<string?>(), It.IsAny<TimeSpan>()))
            .Returns((string?)null);

        var handler = new GetServiceRequestDocumentsQueryHandler(
            requests.Object, Mock.Of<IServiceProviderRepository>(), documents.Object, storage.Object);

        var result = await handler.Handle(new GetServiceRequestDocumentsQuery(request.Id, requesterId, IsAdmin: false), default);

        Assert.Equal(publicUrl, result.Single(d => d.FileName == "old.png").FileUrl);
        Assert.Equal("https://api.cloudinary.com/signed", result.Single(d => d.FileName == "deed.png").FileUrl);
    }
}

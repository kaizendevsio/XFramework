using System.Reflection;
using FluentAssertions;
using NUnit.Framework;
using Storage.Api.Features.Files.Get;
using XFramework.Domain.Shared.Contracts;
using XFramework.Domain.Shared.ServiceIdentity;
using XFramework.Integration.Attributes;
using XFramework.TestInfrastructure;

namespace Storage.IntegrationTests;

[TestFixture]
[Category(TestCategories.Integration)]
[Category(TestCategories.Storage)]
[Category(TestCategories.Auth)]
public sealed class StorageBoltScopeContractTests
{
    private static readonly HashSet<string> ReadHandlers =
    [
        "GetStorageFileMetadataEndpoint",
        "GetStorageFilesEndpoint",
        "GetStoragePublicUrlEndpoint",
        "GetStorageDownloadUrlEndpoint",
        "ValidateStorageFileReferenceEndpoint",
        "ListStorageUploadPartsEndpoint",
        "ValidateChatStorageFileReferenceEndpoint",
        "GetChatStorageDownloadUrlEndpoint",
        "GetSpendingReceiptDownloadUrlEndpoint"
    ];

    private static readonly HashSet<string> ServiceTargetWriteHandlers =
    [
        "ClaimStorageFileEndpoint",
        "DeleteStorageFileEndpoint"
    ];

    [Test]
    public void EveryStorageBoltHandler_RequiresItsOperationScope()
    {
        var handlers = typeof(GetStorageFileMetadataEndpoint).Assembly.GetTypes()
            .Where(type => type.Namespace?.StartsWith("Storage.Api.Features", StringComparison.Ordinal) == true)
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Select(method => (Type: type, Attribute: method.GetCustomAttribute<BoltHandlerAttribute>())))
            .Where(item => item.Attribute is not null)
            .ToList();

        handlers.Should().HaveCount(26);
        foreach (var handler in handlers)
        {
            var expectedScope = ReadHandlers.Contains(handler.Type.Name)
                ? XFrameworkServiceScopes.StorageRead
                : XFrameworkServiceScopes.StorageWrite;
            var expectedScopes = ServiceTargetWriteHandlers.Contains(handler.Type.Name)
                ? new[] { expectedScope, XFrameworkServiceScopes.TenantTarget }
                : [expectedScope];
            handler.Attribute!.RequiredServiceScopes.Should().Equal(expectedScopes);
        }
    }

    [Test]
    public void OwnAvatar_RequiresIdentityCallerButNoStorageManagementCapability()
    {
        var attribute = typeof(Storage.Api.Features.Avatars.UploadOwn.UploadOwnAvatarFileEndpoint)
            .GetMethod("Handle")!.GetCustomAttribute<BoltHandlerAttribute>()!;
        attribute.AllowedServiceCallers.Should().Equal(XFrameworkServiceNames.IdentityServer);
        attribute.RequiredActorCapabilities.Should().BeEmpty();
        attribute.ActorRequirement.Should().Be(XFramework.Integration.Security.ActorRequirement.Required);
    }

    [Test]
    public void SpendingReceipts_RequireWalletsCaller_ButNoStorageCapabilityForTheActor()
    {
        var handlers = typeof(GetStorageFileMetadataEndpoint).Assembly.GetTypes()
            .Where(type => type.Namespace == "Storage.Api.Features.SpendingReceipts")
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Select(method => (Type: type, Attribute: method.GetCustomAttribute<BoltHandlerAttribute>())))
            .Where(item => item.Attribute is not null).ToList();
        handlers.Select(h => h.Type.Name).Should().BeEquivalentTo(
            "UploadSpendingReceiptFileEndpoint", "GetSpendingReceiptDownloadUrlEndpoint",
            "DeleteSpendingReceiptFileEndpoint", "ClaimSpendingReceiptFileEndpoint");
        foreach (var handler in handlers)
        {
            handler.Attribute!.AllowedServiceCallers.Should().Equal(XFrameworkServiceNames.Wallets);
            handler.Attribute.RequiredActorCapabilities.Should().BeEmpty("Wallets checks entry ownership; users never get storage:manage");
            handler.Attribute.ActorRequirement.Should().Be(XFramework.Integration.Security.ActorRequirement.Required);
        }
    }

    [Test]
    public void ChatHandlers_KeepActorCapabilitiesAndInternalCallerBoundaries()
    {
        var handlers = typeof(GetStorageFileMetadataEndpoint).Assembly.GetTypes()
            .Where(type => type.Namespace?.StartsWith("Storage.Api.Features.ChatUploads.", StringComparison.Ordinal) == true)
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Select(method => (Type: type, Attribute: method.GetCustomAttribute<BoltHandlerAttribute>())))
            .Where(item => item.Attribute is not null).ToList();
        handlers.Should().HaveCount(6);
        foreach (var handler in handlers)
        {
            var download = handler.Type.Name == "GetChatStorageDownloadUrlEndpoint";
            handler.Attribute!.RequiredActorCapabilities.Should().Equal(download
                ? StorageAuthorizationCapabilities.View : StorageAuthorizationCapabilities.Create);
            if (download || handler.Type.Name is "CreateChatStorageUploadSessionEndpoint" or "ValidateChatStorageFileReferenceEndpoint")
                handler.Attribute.AllowedServiceCallers.Should().Equal(XFrameworkServiceNames.Communications);
            else
                handler.Attribute.AllowedServiceCallers.Should().BeNullOrEmpty();
        }
    }

    [Test]
    public void UploadPart_AuthorizesBeforeBufferingRequestBody()
    {
        var source = File.ReadAllText(Path.Combine(
            FindRepositoryRoot().FullName,
            "src",
            "Modules",
            "XFramework.Storage",
            "Storage.Api",
            "Features",
            "Sessions",
            "UploadPart",
            "Endpoint.cs"));

        var authorizationIndex = source.IndexOf("invocationAuthorizer.AuthorizeAsync(", StringComparison.Ordinal);
        var boundedBodyReadIndex = source.IndexOf("ReadBoundedBodyAsync(httpRequest.Body", StringComparison.Ordinal);

        authorizationIndex.Should().BeGreaterThanOrEqualTo(0);
        boundedBodyReadIndex.Should().BeGreaterThan(authorizationIndex,
            "unauthorized callers must be rejected before their upload body is buffered");
        source.Should().Contain("if (totalBytes > MaxUploadPartBytes)",
            "chunked request bodies must be bounded even when Content-Length is absent");
        source.Should().NotContain("httpRequest.ContentLength",
            "client-controlled Content-Length must not bypass the authoritative bounded body reader");
    }

    private static DirectoryInfo FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "XFramework.slnx")))
                return directory;

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Repository root could not be found.");
    }
}

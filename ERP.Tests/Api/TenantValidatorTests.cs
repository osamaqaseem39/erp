using ERP.Api.Validators;
using ERP.Shared.DTOs.Core;
using Xunit;

namespace ERP.Tests.Api;

public class TenantValidatorTests
{
    private static CreateTenantDto Dto(string domain, string name = "TEST Company") =>
        new() { Name = name, Domain = domain, Industry = "Manufacturing", Country = "Pakistan", Status = "Active" };

    [Theory]
    [InlineData("testqa")]
    [InlineData("test-qa")]
    [InlineData("testqa.tekvers.com")]
    [InlineData("test-qa.tekvers.com")]
    public void Create_AcceptsNameField_AndHostnames(string domain) =>
        Assert.True(new CreateTenantValidator().Validate(Dto(domain)).IsValid);

    [Theory]
    [InlineData("-bad.com")]
    [InlineData("bad..com")]
    [InlineData("bad com")]
    [InlineData("bad.com.")]
    public void Create_RejectsMalformedDomains(string domain) =>
        Assert.False(new CreateTenantValidator().Validate(Dto(domain)).IsValid);

    [Fact]
    public void Create_RequiresName_ReportedOnNameField()
    {
        var r = new CreateTenantValidator().Validate(Dto("testqa", name: ""));
        Assert.Contains(r.Errors, e => e.PropertyName == "Name");
    }

    [Fact]
    public void Update_AllowsPartialBody() =>
        Assert.True(new UpdateTenantValidator().Validate(new UpdateTenantDto { Id = Guid.NewGuid(), Industry = "Retail" }).IsValid);
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Search.Api.DTOs;
using Search.Core.Interfaces;
using Search.Core.Models;

namespace Search.Tests.Api;

public class SearchEndpointsTests : IClassFixture<ApiTestFactory>
{
    private readonly ApiTestFactory _factory;

    public SearchEndpointsTests(ApiTestFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task SearchJobs_WithInvalidPage_ReturnsBadRequest()
    {
        // Arrange
        var client = _factory.CreateClient();

        // Act
        var response = await client.GetAsync("/api/search/jobs?page=-1");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SearchJobs_WithInvalidSize_ReturnsBadRequest()
    {
        // Arrange
        var client = _factory.CreateClient();

        // Act
        var response = await client.GetAsync("/api/search/jobs?size=150");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SearchJobs_WithOffsetBeyondPaginationLimit_ReturnsBadRequest()
    {
        // Arrange — from = 26 * 20 = 520 > 500
        var mockSearchService = new Mock<ISearchService>();

        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(mockSearchService.Object);
            });
        }).CreateClient();

        // Act
        var response = await client.GetAsync("/api/search/jobs?q=engineer&page=26&size=20");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        mockSearchService.Verify(
            s => s.SearchJobsAsync(It.IsAny<SearchQuery>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SearchJobs_WithMaxAllowedOffset_ReturnsOk()
    {
        // Arrange — from = 25 * 20 = 500 is the boundary and must stay valid
        var mockSearchService = new Mock<ISearchService>();
        SearchQuery? capturedQuery = null;

        mockSearchService
            .Setup(s => s.SearchJobsAsync(It.IsAny<SearchQuery>(), It.IsAny<CancellationToken>()))
            .Callback<SearchQuery, CancellationToken>((q, _) => capturedQuery = q)
            .ReturnsAsync(SearchResult<JobDocument>.Empty(25, 20));

        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(mockSearchService.Object);
            });
        }).CreateClient();

        // Act
        var response = await client.GetAsync("/api/search/jobs?q=engineer&page=25&size=20");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        mockSearchService.Verify(
            s => s.SearchJobsAsync(It.IsAny<SearchQuery>(), It.IsAny<CancellationToken>()),
            Times.Once);
        capturedQuery.Should().NotBeNull();
        capturedQuery!.From.Should().Be(500);
    }

    [Fact]
    public async Task SearchJobs_WithLargePageAndMaxSize_ReturnsBadRequest()
    {
        // Arrange — from = 6 * 100 = 600 > 500
        var mockSearchService = new Mock<ISearchService>();

        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(mockSearchService.Object);
            });
        }).CreateClient();

        // Act
        var response = await client.GetAsync("/api/search/jobs?page=6&size=100");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        mockSearchService.Verify(
            s => s.SearchJobsAsync(It.IsAny<SearchQuery>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData(55, HttpStatusCode.OK)]          // last page reported for size 9 (offset 495)
    [InlineData(56, HttpStatusCode.BadRequest)]  // offset 504
    [InlineData(300_000_000, HttpStatusCode.BadRequest)] // page * size overflows int
    public async Task SearchJobs_WebPageSize_ServesExactlyTheReportedPages(int page, HttpStatusCode expected)
    {
        var mockSearchService = new Mock<ISearchService>();
        mockSearchService
            .Setup(s => s.SearchJobsAsync(It.IsAny<SearchQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SearchResult<JobDocument>.Empty(page, 9));

        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(mockSearchService.Object);
            });
        }).CreateClient();

        var response = await client.GetAsync($"/api/search/jobs?page={page}&size=9");

        response.StatusCode.Should().Be(expected);
    }

    [Fact]
    public async Task SearchJobs_WithValidParams_ReturnsMatchingJobs()
    {
        // Arrange
        var mockSearchService = new Mock<ISearchService>();
        var sampleDocs = new List<JobDocument>
        {
            new()
            {
                Id = "job-1",
                Title = "Senior Backend Developer",
                CompanyName = "TechCorp",
                Location = "Da Nang",
                SalaryMin = 25000000,
                SalaryMax = 45000000,
                CategoryName = "IT / Software"
            }
        };

        var expectedResult = SearchResult<JobDocument>.Create(sampleDocs, 1, 0, 20);

        mockSearchService
            .Setup(s => s.SearchJobsAsync(It.IsAny<SearchQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedResult);

        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(mockSearchService.Object);
            });
        }).CreateClient();

        // Act
        var response = await client.GetAsync("/api/search/jobs?q=Backend&location=Da%20Nang");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<JobSearchResponseDto>();

        result.Should().NotBeNull();
        result!.Total.Should().Be(1);
        result.Items.Should().HaveCount(1);
        result.Items[0].Title.Should().Be("Senior Backend Developer");
        result.Items[0].CompanyName.Should().Be("TechCorp");
    }

    [Fact]
    public async Task SearchJobs_WhenNoResults_ReturnsOkWithGracefulMessage()
    {
        // Arrange
        var mockSearchService = new Mock<ISearchService>();
        var emptyResult = SearchResult<JobDocument>.Empty(0, 20);

        mockSearchService
            .Setup(s => s.SearchJobsAsync(It.IsAny<SearchQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(emptyResult);

        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(mockSearchService.Object);
            });
        }).CreateClient();

        // Act
        var response = await client.GetAsync("/api/search/jobs?q=nonexistentjob");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<JobSearchResponseDto>();

        result.Should().NotBeNull();
        result!.Total.Should().Be(0);
        result.Items.Should().BeEmpty();
        result.Message.Should().Be("No jobs found matching your criteria");
    }

    [Fact]
    public async Task SearchJobs_WithSkillsParam_PassesSkillsToQuery()
    {
        // Arrange
        var mockSearchService = new Mock<ISearchService>();
        SearchQuery? capturedQuery = null;

        mockSearchService
            .Setup(s => s.SearchJobsAsync(It.IsAny<SearchQuery>(), It.IsAny<CancellationToken>()))
            .Callback<SearchQuery, CancellationToken>((q, _) => capturedQuery = q)
            .ReturnsAsync(SearchResult<JobDocument>.Empty(0, 20));

        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(mockSearchService.Object);
            });
        }).CreateClient();

        // Act
        var response = await client.GetAsync("/api/search/jobs?skills=C%23%2C%20.NET");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        capturedQuery.Should().NotBeNull();
        capturedQuery!.Skills.Should().Be("C#, .NET");
    }

    [Fact]
    public async Task SearchJobs_WithSkillOpAndMultiValueFilters_PassesThemToQuery()
    {
        var mockSearchService = new Mock<ISearchService>();
        SearchQuery? capturedQuery = null;

        mockSearchService
            .Setup(s => s.SearchJobsAsync(It.IsAny<SearchQuery>(), It.IsAny<CancellationToken>()))
            .Callback<SearchQuery, CancellationToken>((q, _) => capturedQuery = q)
            .ReturnsAsync(SearchResult<JobDocument>.Empty(0, 20));

        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(mockSearchService.Object);
            });
        }).CreateClient();

        var response = await client.GetAsync(
            "/api/search/jobs?skills=C%23,React&skillOp=and&employmentType=FullTime,PartTime&experienceLevel=Mid,Senior");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        capturedQuery.Should().NotBeNull();
        capturedQuery!.MatchAllSkills.Should().BeTrue();
        capturedQuery.SkillList.Should().Equal("C#", "React");
        capturedQuery.EmploymentTypes.Should().Equal("FullTime", "PartTime");
        capturedQuery.ExperienceLevels.Should().Equal("Mid", "Senior");
    }

    [Fact]
    public async Task SearchJobs_WithRegion_PassesItToQuery()
    {
        var mockSearchService = new Mock<ISearchService>();
        SearchQuery? capturedQuery = null;

        mockSearchService
            .Setup(s => s.SearchJobsAsync(It.IsAny<SearchQuery>(), It.IsAny<CancellationToken>()))
            .Callback<SearchQuery, CancellationToken>((q, _) => capturedQuery = q)
            .ReturnsAsync(SearchResult<JobDocument>.Empty(0, 20));

        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(mockSearchService.Object);
            });
        }).CreateClient();

        var response = await client.GetAsync("/api/search/jobs?region=North&location=C%E1%BA%A7u%20Gi%E1%BA%A5y");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        capturedQuery.Should().NotBeNull();
        capturedQuery!.NormalizedRegion.Should().Be(VietnamRegions.North);
        capturedQuery.Location.Should().Be("Cầu Giấy");
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("Mi%E1%BB%81n%20B%E1%BA%AFc")]
    [InlineData("north,south")]
    public async Task SearchJobs_InvalidRegion_Returns400(string region)
    {
        var mockSearchService = new Mock<ISearchService>();
        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(mockSearchService.Object);
            });
        }).CreateClient();

        var response = await client.GetAsync($"/api/search/jobs?region={region}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        mockSearchService.Verify(
            s => s.SearchJobsAsync(It.IsAny<SearchQuery>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task SearchJobs_InvalidSkillOp_Returns400()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/search/jobs?skills=C%23&skillOp=xor");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SearchJobs_WithoutSkills_SkillsIsNull()
    {
        // Arrange
        var mockSearchService = new Mock<ISearchService>();
        SearchQuery? capturedQuery = null;

        mockSearchService
            .Setup(s => s.SearchJobsAsync(It.IsAny<SearchQuery>(), It.IsAny<CancellationToken>()))
            .Callback<SearchQuery, CancellationToken>((q, _) => capturedQuery = q)
            .ReturnsAsync(SearchResult<JobDocument>.Empty(0, 20));

        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(mockSearchService.Object);
            });
        }).CreateClient();

        // Act
        await client.GetAsync("/api/search/jobs?q=dev");

        // Assert
        capturedQuery.Should().NotBeNull();
        capturedQuery!.Skills.Should().BeNull();
    }

    [Fact]
    public async Task SuggestJobs_WithoutQuery_ReturnsBadRequest()
    {
        // Arrange
        var client = _factory.CreateClient();

        // Act
        var response = await client.GetAsync("/api/search/suggest?q=");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SuggestJobs_WithValidQuery_ReturnsSuggestionsList()
    {
        // Arrange
        var mockSearchService = new Mock<ISearchService>();
        var suggestions = new List<string> { "Software Engineer", "Solutions Architect" };

        mockSearchService
            .Setup(s => s.SuggestAsync("Soft", 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(suggestions);

        var client = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(mockSearchService.Object);
            });
        }).CreateClient();

        // Act
        var response = await client.GetAsync("/api/search/suggest?q=Soft");

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var result = await response.Content.ReadFromJsonAsync<List<string>>();

        result.Should().NotBeNull();
        result.Should().BeEquivalentTo(suggestions);
    }
}

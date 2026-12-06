using BoardOil.Abstractions.DataAccess;
using BoardOil.Abstractions.OAuth;
using BoardOil.Api.Configuration;
using BoardOil.Api.OAuth;
using BoardOil.Contracts.Configuration;
using BoardOil.Data.Abstractions.Configuration;
using BoardOil.Data.Abstractions.Entities;
using BoardOil.Data.Abstractions.Jobs;
using BoardOil.Services.Configuration;
using BoardOil.Services.Jobs;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BoardOil.Api.Tests;

public sealed class ConfigurationServiceTests
{
    [Fact]
    public async Task GetConfigurationAsync_WhenNoOverride_ShouldReturnNullBaseUrl()
    {
        // Arrange
        var repository = new InMemoryAppSettingRepository();
        var scopes = new FakeDbContextScopeFactory();
        var service = CreateConfigurationService(repository, scopes);

        // Act
        var result = await service.GetConfigurationAsync();

        // Assert
        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.True(result.Data!.AllowInsecureCookies);
        Assert.Null(result.Data.McpPublicBaseUrl);
        Assert.False(result.Data.OAuthLifecycleDiagnosticsEnabled);
        Assert.Equal(
            OAuthTokenAuditRetention.RetentionDays,
            result.Data.OAuthLifecycleDiagnosticsRetentionDays);
    }

    [Fact]
    public async Task UpdateConfigurationAsync_WithValidUrl_ShouldNormaliseAndPersist()
    {
        // Arrange
        var repository = new InMemoryAppSettingRepository();
        var scopes = new FakeDbContextScopeFactory();
        var service = CreateConfigurationService(repository, scopes);

        // Act
        var result = await service.UpdateConfigurationAsync(
            new UpdateConfigurationRequest("https://boardoil.example.com/", false, "UTC"));

        // Assert
        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Equal("https://boardoil.example.com", result.Data!.McpPublicBaseUrl);
        Assert.Equal(1, scopes.SaveChangesCallCount);

        var persisted = await repository.GetByKeyAsync("mcp_public_base_url");
        Assert.NotNull(persisted);
        Assert.Equal("https://boardoil.example.com", persisted!.Value);
    }

    [Fact]
    public async Task UpdateConfigurationAsync_WithNullValue_ShouldClearExistingOverride()
    {
        // Arrange
        var repository = new InMemoryAppSettingRepository();
        repository.Add(new EntityAppSetting
        {
            Key = "mcp_public_base_url",
            Value = "https://old.example.com"
        });
        var scopes = new FakeDbContextScopeFactory();
        var service = CreateConfigurationService(repository, scopes);

        // Act
        var result = await service.UpdateConfigurationAsync(
            new UpdateConfigurationRequest(null, false, "UTC"));

        // Assert
        Assert.True(result.Success);
        Assert.NotNull(result.Data);
        Assert.Null(result.Data!.McpPublicBaseUrl);
        Assert.Equal(1, scopes.SaveChangesCallCount);
        Assert.Null(await repository.GetByKeyAsync("mcp_public_base_url"));
    }

    [Theory]
    [InlineData("relative/path", "mcpPublicBaseUrl must be an absolute URL.")]
    [InlineData("ftp://boardoil.example.com", "mcpPublicBaseUrl must use http or https.")]
    [InlineData("https://test-user@boardoil.example.com", "mcpPublicBaseUrl cannot include a username or password.")]
    [InlineData("https://test-user:test-password@boardoil.example.com", "mcpPublicBaseUrl cannot include a username or password.")]
    [InlineData("https://boardoil.example.com/?query=value", "mcpPublicBaseUrl cannot include query string or fragment.")]
    public async Task UpdateConfigurationAsync_WithInvalidUrl_ShouldReturnBadRequestAndLeaveStateUnchanged(string url, string message)
    {
        // Arrange
        var repository = new InMemoryAppSettingRepository();
        repository.Add(new EntityAppSetting
        {
            Key = "mcp_public_base_url",
            Value = "https://stable.example.com"
        });
        var scopes = new FakeDbContextScopeFactory();
        var service = CreateConfigurationService(repository, scopes);

        // Act
        var result = await service.UpdateConfigurationAsync(
            new UpdateConfigurationRequest(url, true, "UTC"));

        // Assert
        Assert.False(result.Success);
        Assert.Equal(400, result.StatusCode);
        Assert.Equal([message], result.ValidationErrors!["mcpPublicBaseUrl"]);
        Assert.Equal(0, scopes.SaveChangesCallCount);

        var persisted = await repository.GetByKeyAsync("mcp_public_base_url");
        Assert.NotNull(persisted);
        Assert.Equal("https://stable.example.com", persisted!.Value);
    }

    [Fact]
    public async Task UpdateConfigurationAsync_WhenDiagnosticsEnabled_ShouldPersistAndApplyImmediately()
    {
        // Arrange
        var repository = new InMemoryAppSettingRepository();
        var scopes = new FakeDbContextScopeFactory();
        var captureState = new OAuthTokenAuditCaptureState();
        var service = CreateConfigurationService(repository, scopes, captureState);

        // Act
        var result = await service.UpdateConfigurationAsync(
            new UpdateConfigurationRequest(null, true, "UTC"));

        // Assert
        Assert.True(result.Success);
        Assert.True(result.Data!.OAuthLifecycleDiagnosticsEnabled);
        Assert.True(captureState.IsEnabled);
        Assert.Equal(1, scopes.SaveChangesCallCount);
        var persisted = await repository.GetByKeyAsync(
            "oauth_lifecycle_diagnostics_enabled");
        Assert.Equal("true", persisted!.Value);
    }

    [Fact]
    public async Task UpdateConfigurationAsync_WhenDiagnosticsDisabled_ShouldPersistAndApplyImmediately()
    {
        // Arrange
        var repository = new InMemoryAppSettingRepository();
        repository.Add(new EntityAppSetting
        {
            Key = "oauth_lifecycle_diagnostics_enabled",
            Value = "True"
        });
        var scopes = new FakeDbContextScopeFactory();
        var captureState = new OAuthTokenAuditCaptureState();
        captureState.SetEnabled(true);
        var service = CreateConfigurationService(repository, scopes, captureState);

        // Act
        var result = await service.UpdateConfigurationAsync(
            new UpdateConfigurationRequest(null, false, "UTC"));

        // Assert
        Assert.True(result.Success);
        Assert.False(result.Data!.OAuthLifecycleDiagnosticsEnabled);
        Assert.False(captureState.IsEnabled);
        Assert.Equal(1, scopes.SaveChangesCallCount);
        var persisted = await repository.GetByKeyAsync(
            "oauth_lifecycle_diagnostics_enabled");
        Assert.Equal("false", persisted!.Value);
    }

    private static ConfigurationService CreateConfigurationService(
        InMemoryAppSettingRepository appSettingRepository,
        FakeDbContextScopeFactory scopes,
        OAuthTokenAuditCaptureState? captureState = null)
    {
        var jwtOptions = new JwtAuthOptions
        {
            AllowInsecureCookies = true
        };

        var gate = new SchedulingGate();
        var timeZones = new SystemTimeZoneService(scopes, appSettingRepository, new EmptySchedulerStates(), gate, TimeProvider.System);
        return new ConfigurationService(
            jwtOptions,
            captureState ?? new OAuthTokenAuditCaptureState(),
            scopes,
            appSettingRepository, timeZones, gate);
    }

    private sealed class EmptySchedulerStates : IScheduledJobSchedulerStateRepository
    {
        public Task<IReadOnlyList<EntityScheduledJobSchedulerState>> ListAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<EntityScheduledJobSchedulerState>>([]);
        public Task<EntityScheduledJobSchedulerState?> GetByNameAsync(string name, CancellationToken cancellationToken = default) => Task.FromResult<EntityScheduledJobSchedulerState?>(null);
        public IQueryable<EntityScheduledJobSchedulerState> Query() => Array.Empty<EntityScheduledJobSchedulerState>().AsQueryable();
        public EntityScheduledJobSchedulerState? Get(int id) => null;
        public void Add(EntityScheduledJobSchedulerState entity) => throw new NotSupportedException();
        public void AddRange(IEnumerable<EntityScheduledJobSchedulerState> entities) => throw new NotSupportedException();
        public void Remove(EntityScheduledJobSchedulerState entity) => throw new NotSupportedException();
        public void RemoveRange(IEnumerable<EntityScheduledJobSchedulerState> entities) => throw new NotSupportedException();
    }

    private sealed class InMemoryAppSettingRepository : IAppSettingRepository
    {
        private readonly List<EntityAppSetting> _settings = [];
        private int _nextId = 1;

        public IQueryable<EntityAppSetting> Query() => _settings.AsQueryable();

        public EntityAppSetting? Get(int id) => _settings.FirstOrDefault(x => x.Id == id);

        public void Add(EntityAppSetting entity)
        {
            if (entity.Id == 0)
            {
                entity.Id = _nextId++;
            }

            _settings.Add(entity);
        }

        public void AddRange(IEnumerable<EntityAppSetting> entities)
        {
            foreach (var entity in entities)
            {
                Add(entity);
            }
        }

        public void Remove(EntityAppSetting entity)
        {
            _settings.Remove(entity);
        }

        public void RemoveRange(IEnumerable<EntityAppSetting> entities)
        {
            foreach (var entity in entities.ToArray())
            {
                _settings.Remove(entity);
            }
        }

        public Task<EntityAppSetting?> GetByKeyAsync(string key)
        {
            var setting = _settings.SingleOrDefault(x => string.Equals(x.Key, key, StringComparison.Ordinal));
            return Task.FromResult(setting);
        }
    }

    private sealed class FakeDbContextScopeFactory : IDbContextScopeFactory
    {
        public int SaveChangesCallCount { get; private set; }

        public IDbContextScope Create(DbContextScopeOption joiningOption = DbContextScopeOption.JoinExisting)
        {
            _ = joiningOption;
            return new FakeScope(this);
        }

        public IDbContextReadOnlyScope CreateReadOnly(DbContextScopeOption joiningOption = DbContextScopeOption.JoinExisting)
        {
            _ = joiningOption;
            return new FakeScope(this);
        }

        public IDbContextScope CreateWithTransaction(System.Data.IsolationLevel isolationLevel)
        {
            _ = isolationLevel;
            return new FakeScope(this);
        }

        public IDbContextReadOnlyScope CreateReadOnlyWithTransaction(System.Data.IsolationLevel isolationLevel)
        {
            _ = isolationLevel;
            return new FakeScope(this);
        }

        public IDisposable SuppressAmbientContext() => new NoopDisposable();

        private sealed class FakeScope(FakeDbContextScopeFactory owner) : IDbContextReadOnlyScope
        {
            public IDbContextCollection DbContexts { get; } = new FakeDbContextCollection();

            public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
            {
                _ = cancellationToken;
                owner.SaveChangesCallCount++;
                return Task.FromResult(0);
            }

            public Task Transaction(Func<IDbContextTransactionScope, IDbContextTransaction, Task> executor)
            {
                _ = executor;
                return Task.CompletedTask;
            }

            public void Dispose()
            {
            }
        }

        private sealed class FakeDbContextCollection : IDbContextCollection
        {
            public TDbContext Get<TDbContext>() where TDbContext : DbContext =>
                throw new NotSupportedException();

            public int Commit() => 0;

            public Task<int> CommitAsync(CancellationToken cancellationToken = default)
            {
                _ = cancellationToken;
                return Task.FromResult(0);
            }

            public void Rollback()
            {
            }

            public void Dispose()
            {
            }
        }

        private sealed class NoopDisposable : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}

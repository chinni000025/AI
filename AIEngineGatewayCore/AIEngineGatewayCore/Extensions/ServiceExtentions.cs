using AIEngineConnectivity.Constants;
using AIEngineConnectivity.DTOs;
using AIEngineConnectivity.EngineCore;
using AIEngineConnectivity.Helpers;
using AIEngineConnectivity.Models;
using AIEngineConnectivity.Repositories;
using AIEngineConnectivity.Services;
using AIEngineGateway.BackgroundServices;
using AIEngineGateway.BackgroundServices.Jobs;
using AIEngineGateway.Contracts;
using AIEngineGateway.EngineInfrastructure;
using AIEngineGateway.EngineInfrastructure.RateLimiter;
using AIEngineGateway.EngineInfrastructure.UserRateLimiter;
using AIEngineGateway.Helpers;
using AIEngineGateway.Repositories;
using AIEngineGateway.service;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Quartz;
using Serilog;
using System.Security.Claims;
using System.Threading.RateLimiting;
using static AIEngineConnectivity.Constants.EngineConstants;

namespace AIEngineGateway.Extensions
{
    public static class ServiceExtensions
    {
        public static void AddEngineServices(this IServiceCollection services, IConfiguration config)
        {
            EngineDataBaseServices(services);
            EngineConfiguration(services);
            EngineRepositories(services);
            EngineServices(services);
            EncryptionExtensions(services);
            EngineConfiguration(services, config);
            CleanUpJobs(services);
            CorsOrigin(services);
            Logger();
            AddEngineQuartzServices(services);
            EngineDriveRateLimiters(services);
            AddGatewayToNexusHttpClients(services, config);
        }

        public static void EngineDataBaseServices(IServiceCollection services)
        {

            services.AddDbContext<SqlServerEngineContext>((ServiceProvider, Options) =>
             {
                 var configurator = ServiceProvider.GetRequiredService<EngineDbConfigurator>();
                 configurator.ConfigureEngineDataBase(ServiceProvider, Options, DataBaseProvider.SqlServer);
             });

            services.AddDbContext<PostgreSqlEngineContext>((ServiceProvider, Options) =>
            {
                var configurator = ServiceProvider.GetRequiredService<EngineDbConfigurator>();
                configurator.ConfigureEngineDataBase(ServiceProvider, Options, DataBaseProvider.PostgreSql);
            });

            services.AddScoped<EngineContext>(ServiceProvider =>
            {
                var engineConfig = ServiceProvider.GetRequiredService<EngineConfig>();
                if (!engineConfig.IsEngineConfig())
                {
                    return ServiceProvider.GetRequiredService<SqlServerEngineContext>();
                }

                return engineConfig.GetDatabaseType() switch
                {
                    DataBaseProvider.SqlServer => ServiceProvider.GetRequiredService<SqlServerEngineContext>(),
                    DataBaseProvider.PostgreSql => ServiceProvider.GetRequiredService<PostgreSqlEngineContext>(),
                    _ => throw new NotSupportedException($"The database provider '{engineConfig.GetDatabaseType()}' is not supported.")
                };
            });
        }

        public static void EngineConfiguration(IServiceCollection services)
        {
            services.AddSingleton<EngineConfig>();
            services.AddSingleton<IEngineConfigService>(sp => sp.GetRequiredService<EngineConfig>());
            services.AddSingleton<DataBaseIntialiationServices>();
            services.AddSingleton<EngineRecoveryKeyService>();
            services.AddSingleton<IEngineRecoveryKeyService>(sp => sp.GetRequiredService<EngineRecoveryKeyService>());
            services.AddSingleton<StartUpMigrations>();
            services.AddSingleton<EngineState>();
            services.AddHttpContextAccessor();
            services.AddEndpointsApiExplorer();
            services.AddControllers().AddNewtonsoftJson();
            services.AddScoped<IDataBaseProviderFactory, DataBaseProviderFactory>();
            services.AddScoped<PostgreServerProvider>();
            services.AddScoped<SqlServerProvider>();
            services.AddScoped<EngineDbConfigurator>();
            services.AddScoped<IEngineDataBaseService, EngineConfigureService>();
        }

        public static void EngineRepositories(IServiceCollection services)
        {
            services.AddScoped<IRepositoryWrapper, RepositoryWrapper>();
            services.AddScoped(typeof(IEngineRepoBase<>), typeof(EngineRepoBase<>));
            services.AddScoped<IIdentityRepository, IdentityRepository>();
            services.AddScoped<IConversationRepository, ConversationRepository>();
            services.AddScoped<IConnectionRepository, ConnectionRepository>();
            services.AddScoped<IDataProtectionKeyRepository, DataProtectionKeyRepository>();
            services.AddScoped<IEngineNotificationRepository, EngineNotificationRepository>();
            services.AddScoped<IEngineDriveRepository, EngineDriveRepository>();
            services.AddScoped<IEngineRecycleBinRepository, EngineRecycleBinRepository>();
        }

        public static void EngineServices(IServiceCollection services)
        {
            services.AddScoped<IEngineStartUpService, EngineStartUpService>();
            services.AddScoped<IEngineConnectionService, EngineConnectionService>();
            services.AddScoped<IIdentityHelper, IdentityHelpers>();
            services.AddScoped<IIdentityService, IdentityService>();
            services.AddSingleton<IUserService, UserService>();
            services.AddScoped<ITokenService, TokenService>();
            services.AddScoped<IConversationService, ConversationService>();
            services.AddScoped<IPasswordService, PasswordServices>();
            services.AddSingleton<IEngineScheduler, EngineScheduler>();
            services.AddScoped<IEngineNotificationService, EngineNotificationService>();
            services.AddScoped<IEngineDriveService, EngineDriveService>();
            services.AddScoped<IEngineRecycleBinService, EngineRecycleBinService>();
            services.AddKeyedScoped<IRecycleItemHandler, ConversationRecycleHandler>(RecycleItem.conversation);
            services.AddKeyedScoped<IRecycleItemHandler, EngineFileRecycleHandler>(RecycleItem.EngineFile);
            services.AddSingleton<IServiceTokenIssuer, RsaServiceTokenIssuer>();
        }

        public static void EngineConfiguration(IServiceCollection services, IConfiguration config)
        {
            services.Configure<SmtpConfiguration>(config.GetSection("Smtp"));
            services.Configure<JWTConfiguration>(config.GetSection("Jwt"));
            services.Configure<GeminiAPiKeyConfiguration>(config.GetSection("Gemini"));
            services.Configure<GroqApiKeyConfiguration>(config.GetSection("Groq"));
            services.Configure<HuggingFaceApiKeyConfiguration>(config.GetSection("HuggingFace"));
            services.Configure<OpenRouterAPiKeyConfiguration>(config.GetSection("OpenRouter"));
            services.Configure<CohereApiKeyConfiguration>(config.GetSection("Cohere"));
            services.Configure<NvidiaApiKeyConfiguration>(config.GetSection("Nvidia"));
            services.Configure<WorkerConfiguration>(config.GetSection("WorkersConfiguration"));
            services.Configure<UserRateLimiterOptions>(config.GetSection("UserRateLimiter"));
            services.Configure<ServerRateLimiterOptions>(config.GetSection("ServerRateLimiter"));
            services.Configure<EngineUploadFileTTL>(config.GetSection("EngineUploadFileTTL"));
            services.Configure<ServiceAuthenticationOptions>(config.GetSection(ServiceAuthenticationOptions.SectionName));

            var redisEnabled = config.GetValue<bool>("Redis:Enable", true);
            if (!redisEnabled)
            {
                // Use in-memory user sessions & rate limiting for local dev
                services.AddSingleton<UserBucketStore>();
                services.AddSingleton<UserRateLimiter>();
                services.AddSingleton<IUserRateLimiter>(sp => sp.GetRequiredService<UserRateLimiter>());
                services.AddSingleton<ServerRateLimiter>();
                services.AddSingleton<IServerRateLimiter>(sp => sp.GetRequiredService<ServerRateLimiter>());
                services.AddSingleton<IUserSessionManager, UserSessionManager>();
            }
        }

        public static void EncryptionExtensions(IServiceCollection services)
        {
            services.AddScoped<IEncryptionService, EncryptionService>();
            services.AddSingleton<EnginePrivateKey>();
        }

        public static void CleanUpJobs(IServiceCollection services)
        {
            services.AddHostedService<DataBaseCleanUpServices>();
            // services.AddHostedService<UserBucketCleanUpHostedService>(); // Migrated to Redis: rate limiter keys expire automatically via TTL
            services.AddHostedService<RestoreEngineNotifications>();
            services.AddHostedService<CleanSessionsAndChunks>();
            services.AddScoped<ICleanUpJob, RefreshTokenCleanUpJob>();
        }

        public static void CorsOrigin(IServiceCollection services)
        {
            services.AddCors(options =>
            {
                options.AddPolicy("AllowAngular", policy =>
                {
                    policy.WithOrigins("http://localhost:4200")
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials()
                    .WithExposedHeaders("X-Correlation-ID");
                });
            });
        }

        public static void Logger()
        {
            Directory.CreateDirectory(EngineConstants.EngineLogDirectory);
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.Hosting.Lifetime", Serilog.Events.LogEventLevel.Information)
                .Enrich.FromLogContext()
                .WriteTo.Console()
                .WriteTo.File(
                    path: EngineConstants.EngineLogPath,
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 5,
                  outputTemplate: "[{Timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{Level:u3}] [{CorrelationId}] {Message:lj}{NewLine}{Exception}")
                .CreateLogger();
        }

        public static void AddEngineQuartzServices(IServiceCollection services)
        {
            var serviceProvider = services.BuildServiceProvider();
            var engineConfig = serviceProvider.GetRequiredService<EngineConfig>();
            services.AddQuartz(p =>
            {
                if (engineConfig.IsEngineConfig())
                {
                    var dbProvider = engineConfig.GetDatabaseType();
                    var connectionString = engineConfig.ConnectionString();
                    p.UsePersistentStore(store =>
                    {
                        store.UseProperties = true;
                        store.UseSystemTextJsonSerializer();
                        store.PerformSchemaValidation = false;

                        //  Coordinates scheduled jobs across all nodes via database row locks
                        store.UseClustering(cluster =>
                        {
                            cluster.CheckinInterval = TimeSpan.FromSeconds(15);
                            cluster.CheckinMisfireThreshold = TimeSpan.FromSeconds(20);
                        });

                        if (dbProvider == DataBaseProvider.SqlServer)
                        {
                            store.UseSqlServer(sql =>
                            {
                                sql.ConnectionString = connectionString;
                                sql.TablePrefix = "QRTZ_";
                            });
                        }
                        else if (dbProvider == DataBaseProvider.PostgreSql)
                        {
                            store.UsePostgres(postgres =>
                            {
                                postgres.ConnectionString = connectionString;
                                postgres.TablePrefix = "qrtz_";
                            });
                        }
                    });
                }
                else { return; }
            });

            services.AddQuartzHostedService(options =>
            {
                options.WaitForJobsToComplete = true;
            });
        }


        public static void EngineInternalServicePolicies(IServiceCollection services)
        {
            services.AddAuthorization(options =>
            {
                options.AddPolicy("NexusAuthPing",
                    policy =>
                    {
                        policy.AddAuthenticationSchemes(ServiceAuthenticationDefaults.NexusScheme);
                        policy.RequireAuthenticatedUser();
                        policy.RequireAssertion(context => ServiceAuthenticationDefaults.HasScope(
                                context.User,
                                ServiceAuthenticationDefaults.NexusAuthPingScope));
                    });
            });
        }

        public static IServiceCollection AddGatewayToNexusHttpClients(IServiceCollection services, IConfiguration config)
        {
            var nexusBaseUrl = config["Nexus:InternalBaseUrl"];
            if (string.IsNullOrWhiteSpace(nexusBaseUrl))
                throw new InvalidOperationException("Configuration 'Nexus:InternalBaseUrl' is required.");

            var nexusBaseAddress = new Uri(nexusBaseUrl, UriKind.Absolute);
            services.AddHttpClient("NexusInternal", client =>
            {
                client.BaseAddress = nexusBaseAddress;
                client.Timeout = TimeSpan.FromSeconds(5);
            }).AddHttpMessageHandler(sp => new ServiceTokenDelegatingHandler(
                        sp.GetRequiredService<IServiceTokenIssuer>(),
                        ServiceAuthenticationDefaults.NexusAuthPingScope));

            services.AddHttpClient("NexusJobs", client =>
            {
                client.BaseAddress = nexusBaseAddress;
                client.Timeout = TimeSpan.FromSeconds(5);
            })
            .AddHttpMessageHandler(sp => new ServiceTokenDelegatingHandler(
                    sp.GetRequiredService<IServiceTokenIssuer>(),
                    ServiceAuthenticationDefaults.NexusDispatchScope));

            return services;
        }

        public static void EngineDriveRateLimiters(IServiceCollection services)
        {
            services.AddRateLimiter(o =>
            {
                o.RejectionStatusCode = 429; //To Many Requests.

                o.AddPolicy(UploadChunk, ctx =>
                {
                    var userId = ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                    return userId is null ? RateLimitPartition.GetNoLimiter("unauthenticated")
                    : RateLimitPartition.GetConcurrencyLimiter(userId,
                    _ => new ConcurrencyLimiterOptions
                    {
                        PermitLimit = 6,
                        QueueLimit = 8,
                        QueueProcessingOrder = QueueProcessingOrder.NewestFirst
                    });
                });

                o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
                {
                    if (IsChunk(ctx))
                    {
                        return RateLimitPartition.GetConcurrencyLimiter(
                            "upload-global",
                            _ => new ConcurrencyLimiterOptions
                            {
                                PermitLimit = 100,
                                QueueLimit = 100,
                                QueueProcessingOrder = QueueProcessingOrder.OldestFirst
                            });
                    }
                    return RateLimitPartition.GetNoLimiter("other");
                });

                o.OnRejected = (ctx, ct) =>
                {
                    ctx.HttpContext.Response.Headers.RetryAfter = "3";
                    return ValueTask.CompletedTask;
                };
            });
        }

        public static bool IsChunk(HttpContext ctx) =>
        ctx.GetEndpoint()?.Metadata.GetMetadata<SkipLeakyBucketAttribute>() != null;
    }
}
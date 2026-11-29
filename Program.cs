using AspNetCoreRateLimit;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Npgsql;
using SmashCourt_BE.Common;
using SmashCourt_BE.Configurations;
using SmashCourt_BE.Data;
using SmashCourt_BE.DTOs.Auth;
using SmashCourt_BE.Extensions;
using SmashCourt_BE.Helpers;
using SmashCourt_BE.Infrastructure.CodeGeneration;
using SmashCourt_BE.Infrastructure.Telemetry;
using SmashCourt_BE.Integrations.AI;
using SmashCourt_BE.Jobs;
using SmashCourt_BE.Jobs.Interfaces;
using SmashCourt_BE.Middlewares;
using SmashCourt_BE.Models.Enums;
using SmashCourt_BE.Repositories;
using SmashCourt_BE.Repositories.IRepository;
using SmashCourt_BE.Services;
using SmashCourt_BE.Services.AccessControl;
using SmashCourt_BE.Services.IService;
using System.IdentityModel.Tokens.Jwt;
using System.Text;

// Console Windows mặc định dùng code page cũ nên chữ tiếng Việt trong log thành dấu "?"; đầu ra bị chuyển hướng (container, file) đã là UTF-8
if (!Console.IsOutputRedirected)
    Console.OutputEncoding = Encoding.UTF8;

var builder = WebApplication.CreateBuilder(args);

// Cờ đổi lúc chạy (runtime-config/feature-flags.json, chỉ khi có thư mục — bản deploy): nguồn cuối nên thắng appsettings và biến môi trường
builder.Configuration.AddSmashCourtRuntimeOverrides(builder.Environment.ContentRootPath);

// Cấu hình cốt lõi (DB, JWT, OTP) phải có trước khi đăng ký service: thiếu thì dừng ngay, thông báo chỉ nêu tên khóa (Epic 6C, OPS-03)
RequiredConfiguration.EnsureBlockingKeys(builder.Configuration);

// TẮT EnableLegacyTimestampBehavior để làm việc với UTC thuần
// Npgsql sẽ đọc timestamptz ra DateTime với Kind=Utc (không convert sang Local)
// Điều này đảm bảo timestamp luôn nhất quán, không phụ thuộc vào timezone của container
AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", false);

// Database 
var dataSourceBuilder = new NpgsqlDataSourceBuilder(
    builder.Configuration.GetConnectionString("DefaultConnection"));

// Tự động map enum C# sang enum type của PostgreSQL (danh sách ở NpgsqlEnumMappingExtensions)
dataSourceBuilder.MapSmashCourtEnums();

// Auto-prepare theo Database:MaxAutoPrepare (mặc định tắt; chỉ môi trường kiểm thử, đánh giá perf bật, bản deploy không bật, P6-54) — điều kiện và rủi ro ở NpgsqlAutoPrepareExtensions
dataSourceBuilder.UseSmashCourtAutoPrepare(builder.Configuration);

var dataSource = dataSourceBuilder.Build();

// Đăng ký DbContext
builder.Services.AddDbContext<SmashCourtContext>(options =>
    options.UseNpgsql(dataSource));
// Đăng ký Hangfire
builder.Services.AddHangfireServices(builder.Configuration);

// Controllers
builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;

        // Tự động convert DateTime UTC → giờ VN "dd/MM/yyyy HH:mm:ss" trong mọi API response
        options.JsonSerializerOptions.Converters.Add(new SmashCourt_BE.Helpers.VietnamDateTimeConverter());
        options.JsonSerializerOptions.Converters.Add(new SmashCourt_BE.Helpers.NullableVietnamDateTimeConverter());
    });

// Custom model validation response — KHÔNG tắt auto validation, chỉ override format trả về
// Khi [Required]/[MaxLength]/... fail, ASP.NET tự động trả về ApiResponse thống nhất
builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    options.InvalidModelStateResponseFactory = context =>
    {
        var errors = context.ModelState
            .Where(x => x.Value!.Errors.Count > 0)
            .ToDictionary(
                x => x.Key,
                x => x.Value!.Errors.Select(e => e.ErrorMessage).ToArray()
            );

        var response = ApiResponse.Fail(
            message: "Dữ liệu đầu vào không hợp lệ",
            code: ErrorCodes.ValidationError,
            errors: errors
        );

        return new BadRequestObjectResult(response);
    };
});

// Option dùng cho các middleware trả về WriteAsJsonAsync
builder.Services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options =>
{
    options.SerializerOptions.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
});

// Đăng ký Unit of Work
builder.Services.AddScoped<IUnitOfWork, UnitOfWork>();

// Đăng ký DI cho Repositories và Services
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IOtpRepository, OtpRepository>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<ITokenService, TokenService>();
builder.Services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
builder.Services.AddScoped<ILoyaltyTierService, LoyaltyTierService>();
builder.Services.AddScoped<ILoyaltyTierRepository, LoyaltyTierRepository>();
builder.Services.AddScoped<IGoogleAuthService, GoogleAuthService>();
builder.Services.AddScoped<IOAuthAccountRepository, OAuthAccountRepository>();
builder.Services.AddScoped<ILoyaltyService, LoyaltyService>();
builder.Services.AddScoped<ICustomerLoyaltyRepository, CustomerLoyaltyRepository>();
builder.Services.AddScoped<ICustomerHistoryRepository, CustomerHistoryRepository>();
builder.Services.AddScoped<ILoyaltyTransactionRepository, LoyaltyTransactionRepository>();
builder.Services.AddScoped<ICancelPolicyRepository, CancelPolicyRepository>();
builder.Services.AddScoped<ICancelPolicyService, CancelPolicyService>();
builder.Services.AddScoped<ICourtTypeService, CourtTypeService>();
builder.Services.AddScoped<ICourtTypeRepository, CourtTypeRepository>();
builder.Services.AddScoped<IServiceService, ServiceService>();
builder.Services.AddScoped<IServiceRepository, ServiceRepository>();
builder.Services.AddScoped<IBranchService, BranchService>();
builder.Services.AddScoped<IBranchRepository, BranchRepository>();
builder.Services.AddScoped<IUserBranchRepository, UserBranchRepository>();
builder.Services.AddScoped<IBranchScopeResolver, BranchScopeResolver>();
builder.Services.AddScoped<ICourtService, CourtService>();
builder.Services.AddScoped<ICourtRepository, CourtRepository>();
builder.Services.AddScoped<IPromotionService, PromotionService>();
builder.Services.AddScoped<IPromotionRepository, PromotionRepository>();
builder.Services.AddScoped<IPromotionJob, PromotionJob>();
builder.Services.AddScoped<PromotionEngineService>();
builder.Services.AddScoped<ITimeSlotService, TimeSlotService>();
builder.Services.AddScoped<ITimeSlotRepository, TimeSlotRepository>();
builder.Services.AddScoped<ISystemPriceService, SystemPriceService>();
builder.Services.AddScoped<ISystemPriceRepository, SystemPriceRepository>();
builder.Services.AddScoped<IBranchPriceService, BranchPriceService>();
builder.Services.AddScoped<IBranchPriceRepository, BranchPriceRepository>();

builder.Services.AddScoped<IBookingService, BookingService>();
builder.Services.AddScoped<IBookingRepository, BookingRepository>();
builder.Services.AddScoped<ISlotLockRepository, SlotLockRepository>();
builder.Services.AddScoped<ISlotInterestRepository, SlotInterestRepository>();
builder.Services.AddScoped<IInvoiceRepository, InvoiceRepository>();
builder.Services.AddScoped<IPaymentRepository, PaymentRepository>();
builder.Services.AddScoped<IRefundRepository, RefundRepository>();
builder.Services.AddScoped<IBranchServiceRepository, BranchServiceRepository>();
builder.Services.AddScoped<IPaymentService, PaymentService>();
builder.Services.AddScoped<ITimeGridService, TimeGridService>();
builder.Services.AddScoped<IBookingJob, BookingJob>();
builder.Services.AddScoped<IBroadcastService, BroadcastService>();
// Mỗi cổng thanh toán đăng ký một IPaymentGateway; nghiệp vụ thanh toán dùng chung cho mọi cổng
builder.Services.AddScoped<IPaymentGateway, VnPayService>();
builder.Services.AddScoped<IPaymentGatewayResolver, PaymentGatewayResolver>();
builder.Services.AddScoped<IOnlinePaymentStarter, OnlinePaymentStarter>();
builder.Services.AddScoped<IPaymentResultService, PaymentResultService>();
builder.Services.AddScoped<IBranchManagerService, BranchManagerService>();
builder.Services.AddScoped<IBranchStaffService, BranchStaffService>();
builder.Services.AddScoped<IBranchUserService, BranchUserService>();
builder.Services.AddScoped<IUserManagementService, UserManagementService>();
builder.Services.AddScoped<IProfileService, ProfileService>();
builder.Services.AddScoped<ICustomerManagementRepository, CustomerManagementRepository>();
builder.Services.AddScoped<ICustomerManagementService, CustomerManagementService>();
builder.Services.AddScoped<ICodeGeneratorService, PostgresCodeGeneratorService>();
// Report & Analytics
builder.Services.AddScoped<IReportRepository, ReportRepository>();
builder.Services.AddScoped<IReportService, ReportService>();

// Đăng ký các service AI
builder.Services.AddScoped<AIDataPreparationService>();
builder.Services.AddScoped<IAIResponseFormatterService, AIResponseFormatterService>();
builder.Services.AddScoped<IAIService, AIService>();
builder.Services.AddHttpClient<IFastApiClient, FastApiClient>((serviceProvider, client) =>
{
    var configuration = serviceProvider.GetRequiredService<IConfiguration>();
    var aiServiceSection = configuration.GetSection("AIService");
    var baseUrl = aiServiceSection["BaseUrl"] ?? "http://localhost:8000";

    client.BaseAddress = new Uri(baseUrl);
    // Bỏ qua trang cảnh báo của ngrok khi gọi API
    client.DefaultRequestHeaders.Add("ngrok-skip-browser-warning", "true");
    // Set timeout vô cực để tránh HttpClient tự động cancel request giữa chừng khi FastAPI mất nhiều thời gian phản hồi. Polly sẽ bắt lỗi timeout và trả về TimeoutRejectedException, cho phép chúng ta retry hoặc fallback một cách nhất quán.
    client.Timeout = Timeout.InfiniteTimeSpan;
});

// Đăng ký TADSS và cấu hình giữ chỗ: kiểm khi khởi động, đọc qua IOptionsMonitor
builder.Services.AddOptions<BookingPaymentSettings>()
    .Bind(builder.Configuration.GetSection(BookingPaymentSettings.SectionName))
    .ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<BookingPaymentSettings>, BookingPaymentSettingsValidator>();
// Mã mới lấy "bây giờ" qua TimeProvider để test được bằng FakeTimeProvider
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddTadssIntegration(builder.Configuration);
// /health/live, /health/ready, /health/dependencies cho Docker healthcheck và CD (Epic 6C, OPS-04)
builder.Services.AddSmashCourtHealthChecks();
// Metric, trace, log qua OTLP (Epic 6C, OB-BE-1); tắt mặc định, bản deploy bật bằng Telemetry__Enabled
builder.AddSmashCourtTelemetry();
builder.Services.AddScoped<IBookingDepositService, BookingDepositService>();
builder.Services.AddScoped<ISlotInterestNotificationService, SlotInterestNotificationService>();
builder.Services.AddScoped<IBookingApprovalService, BookingApprovalService>();
builder.Services.AddScoped<IBookingNotificationService, BookingNotificationService>();
builder.Services.AddScoped<IBookingCancellationService, BookingCancellationService>();
// Kiểm tính đúng dữ liệu đặt sân (chỉ đọc): dùng chung cho job kiểm định kỳ và bộ test; metric giữ kết quả lượt gần nhất nên là singleton
builder.Services.AddScoped<IBookingInvariantRepository, BookingInvariantRepository>();
builder.Services.AddScoped<IBookingInvariantService, BookingInvariantService>();
builder.Services.AddSingleton<BookingInvariantMetrics>();
// Counter nghiệp vụ (nhánh cọc, kết quả thanh toán, đơn job hủy) dùng chung meter SmashCourt.Booking
builder.Services.AddSingleton<BookingFlowMetrics>();

builder.Services.AddScoped<EmailService>();
builder.Services.AddScoped<OtpService>();
builder.Services.Configure<JwtSettings>(builder.Configuration.GetSection("Jwt"));
builder.Services.Configure<CookieSettings>(builder.Configuration.GetSection("Cookie"));
builder.Services.AddScoped<CookieHelper>();
builder.Services.Configure<GoogleSettings>(
    builder.Configuration.GetSection("Google"));
builder.Services.Configure<CloudinarySettings>(
    builder.Configuration.GetSection("Cloudinary"));
builder.Services.AddScoped<ICloudinaryService, CloudinaryService>();

builder.Services.AddMemoryCache();
builder.Services.AddHttpClient();
builder.Services.AddHttpContextAccessor();

// Cấu hình rate limit cho các endpoint AI
builder.Services.Configure<IpRateLimitOptions>(builder.Configuration.GetSection("IpRateLimiting"));
builder.Services.Configure<IpRateLimitPolicies>(builder.Configuration.GetSection("IpRateLimitPolicies"));
builder.Services.AddInMemoryRateLimiting();
builder.Services.AddSingleton<IRateLimitConfiguration, RateLimitConfiguration>();

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders =
        ForwardedHeaders.XForwardedFor |
        ForwardedHeaders.XForwardedProto |
        ForwardedHeaders.XForwardedHost;

    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

// SignalR
builder.Services.AddSignalR();

// CORS
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowFrontend", policy =>
    {
        policy
            .WithOrigins(
                "http://localhost:3000",
                "https://smashcourt-ai.vercel.app"
            )
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

// Rate limiting đếm theo từng người (user hoặc IP), giới hạn cấu hình ở section RateLimiting
builder.Services.AddSmashCourtRateLimiting(builder.Configuration);

// Swagger
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.CustomSchemaIds(type => type.FullName);
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "API", Version = "v1" });

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Description = "Bearer {token}",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.Http,
        Scheme = "bearer"
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            new string[] {}
        }
    });
});

// JWT
var jwtSettings = builder.Configuration.GetSection("Jwt");
var secretKey = jwtSettings["Key"];

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidateAudience = true,
        ValidateLifetime = true,
        ValidateIssuerSigningKey = true,

        ValidIssuer = jwtSettings["Issuer"],
        ValidAudience = jwtSettings["Audience"],

        IssuerSigningKey = new SymmetricSecurityKey(
            Encoding.UTF8.GetBytes(secretKey!)
        ),

        ClockSkew = TimeSpan.Zero
    };

    options.Events = new JwtBearerEvents
    {
        // Đọc token từ query string cho WebSocket/SignalR
        OnMessageReceived = context =>
        {
            var accessToken = context.Request.Query["access_token"];
            var path = context.Request.Path;
            
            if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
            {
                context.Token = accessToken;
            }
            
            return Task.CompletedTask;
        },
        
        OnAuthenticationFailed = context =>
        {
            context.NoResult();

            if (context.Response.HasStarted)
            {
                return Task.CompletedTask;
            }

            context.Response.StatusCode = 401;
            context.Response.ContentType = "application/json";

            var result = System.Text.Json.JsonSerializer.Serialize(new
            {
                message = "Invalid token",
                detail = context.Exception?.Message ?? "Token không hợp lệ"
            }, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

            return context.Response.WriteAsync(result);
        },

        OnChallenge = context =>
        {
            context.HandleResponse();

            if (context.Response.HasStarted)
            {
                return Task.CompletedTask;
            }

            context.Response.StatusCode = 401;
            context.Response.ContentType = "application/json";

            var result = System.Text.Json.JsonSerializer.Serialize(new
            {
                message = "Unauthorized",
                detail = "Bạn chưa xác thực hoặc thiếu token !"
            }, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

            return context.Response.WriteAsync(result);
        },

        OnForbidden = context =>
        {
            if (context.Response.HasStarted)
            {
                return Task.CompletedTask;
            }

            context.Response.StatusCode = 403;
            context.Response.ContentType = "application/json";

            var result = System.Text.Json.JsonSerializer.Serialize(new
            {
                message = "Forbidden",
                detail = "Bạn không có quyền truy cập vào tài nguyên này !"
            }, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

            return context.Response.WriteAsync(result);
        }
    };

});

// Authorization — đăng ký tất cả policies tập trung
builder.Services.AddAuthorization(AuthorizationPolicies.Register);

var app = builder.Build();

// Khóa của tính năng phụ còn thiếu: chỉ cảnh báo, tính năng đó sẽ lỗi lúc dùng (Epic 6C, OPS-03)
var missingOptionalKeys = RequiredConfiguration.MissingOptionalKeys(app.Configuration);
if (missingOptionalKeys.Count > 0)
{
    app.Logger.LogWarning("Thiếu cấu hình của tính năng phụ (tính năng đó sẽ lỗi khi dùng): {Keys}", string.Join(", ", missingOptionalKeys));
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseForwardedHeaders();
app.UseHttpsRedirection();

// Sử dụng CORS policy đã định nghĩa
app.UseCors("AllowFrontend");

// IP Rate Limiting middleware for AI endpoints
app.UseIpRateLimiting();

// Middleware xử lý lỗi toàn cục — trả về JSON chuẩn
app.UseMiddleware<ExceptionMiddleware>();
// Clear default claim type mapping để giữ nguyên tên claim trong token
JwtSecurityTokenHandler.DefaultInboundClaimTypeMap.Clear();
// Xác thực và phân quyền
app.UseAuthentication();
// Rate limiting theo policy của controller/action; đặt SAU xác thực để đếm theo từng người đã đăng nhập
app.UseRateLimiter();
// Middleware kiểm tra user status (LOCKED/INACTIVE) - chặn ngay lập tức
app.UseMiddleware<UserStatusMiddleware>();
app.UseAuthorization();
// Hangfire dashboard — chỉ cho phép admin xem
app.UseHangfireServices(app.Configuration);

app.MapControllers();
app.MapSmashCourtHealthEndpoints();

// SignalR Hub endpoint
app.MapHub<SmashCourt_BE.Hubs.NotificationHub>("/hubs/notifications");

// Kiểm tra kết nối database
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<SmashCourtContext>();
    try
    {
        await db.Database.CanConnectAsync();
        Console.ForegroundColor = ConsoleColor.Green;
        Console.WriteLine("✓ Database connected successfully");
        Console.ResetColor();
    }
    catch (Exception ex)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine($"✗ Database connection failed: {ex.Message}");
        Console.ResetColor();
    }
}

// Thông báo URL của Hangfire dashboard
Console.WriteLine("http://localhost:8080/hangfire - Dashboard Hangfire (admin only)");

app.Run();

// Cho project test tham chiếu được lớp Program (WebApplicationFactory<Program>)
public partial class Program;

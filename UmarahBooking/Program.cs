using UmarahBooking.Core.Models;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Stripe;
using System.Text;
using UmarahBooking.Core.Interfaces;
using UmarahBooking.Core.Mapping;
using UmarahBooking.Core.Services;
using UmarahBooking.Data.Repositories;
using UmarahBooking.Data.Seed;
using UmarahBooking.Data.DatabaseContext;
using Newtonsoft.Json.Serialization;
using Newtonsoft.Json;

namespace UmarahBooking
{
    public class Program
    {
        public static async Task Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);

            // Configure Controllers with Newtonsoft JSON
            builder.Services.AddControllers().AddNewtonsoftJson(options =>
            {
                options.SerializerSettings.ContractResolver = new CamelCasePropertyNamesContractResolver();
                options.SerializerSettings.NullValueHandling = NullValueHandling.Ignore;
                options.SerializerSettings.Converters.Add(new Newtonsoft.Json.Converters.StringEnumConverter());
            });
            builder.Services.AddEndpointsApiExplorer();

            // Configure AutoMapper
            builder.Services.AddAutoMapper(typeof(MappingProfile).Assembly);

            // Configure Swagger
            ConfigureSwagger(builder.Services);

            // Configure Database
            if (builder.Environment.IsEnvironment("Testing"))
            {
                builder.Services.AddDbContext<ApplicationDbContext>(options =>
                    options.UseInMemoryDatabase("TestDb"));
            }
            else
            {
                builder.Services.AddDbContext<ApplicationDbContext>(options =>
                    options.UseSqlServer(
                        builder.Configuration.GetConnectionString("DefaultConnection"),
                        b => b.MigrationsAssembly(typeof(ApplicationDbContext).Assembly.FullName)));
            }

            // Register HttpClient Factory
            builder.Services.AddHttpClient();

            // Register Application Services
            RegisterServices(builder.Services);

            // Hosted Service
            builder.Services.AddHostedService<BookingExpirationService>();

            // Stripe
            StripeConfiguration.ApiKey = builder.Configuration["Stripe:SecretKey"];

            // Identity
            ConfigureIdentity(builder.Services);

            // Authentication & Authorization
            ConfigureAuthentication(builder.Services, builder.Configuration);
            ConfigureAuthorization(builder.Services);

            // Rate Limiting
            ConfigureRateLimiting(builder.Services);

            // Memory Cache
            builder.Services.AddMemoryCache();

            // CORS - Allow All for Swagger testing
            builder.Services.AddCors(opt =>
            {
                opt.AddPolicy("AllowAll", policy =>
                {
                    policy.AllowAnyOrigin()
                          .AllowAnyHeader()
                          .AllowAnyMethod();
                });
            });

            var app = builder.Build();

            // Seed Database
            await SeedDatabase(app);

            // Configure HTTP Request Pipeline

            // 🔹 Swagger: Enable for Development & Production
            if (app.Environment.IsDevelopment() || app.Environment.IsProduction())
            {
                app.UseSwagger();
                app.UseSwaggerUI(c =>
                {
                    c.SwaggerEndpoint("/swagger/v1/swagger.json", "Manisik API v1");
                    c.RoutePrefix = "swagger"; // https://manisik.runasp.net/swagger
                });
            }
            else
            {
                app.UseHsts();
            }

            // Static files
            app.UseStaticFiles();

            // CORS
            app.UseCors("AllowAll");

            // Rate Limiting
            app.UseRateLimiter();

            // HTTPS
            app.UseHttpsRedirection();

            // Security Headers
            app.Use(async (context, next) =>
            {
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.Headers["X-Frame-Options"] = "DENY";
                context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
                context.Response.Headers["X-XSS-Protection"] = "1; mode=block";
                await next();
            });

            // Authentication & Authorization
            app.UseAuthentication();
            app.UseAuthorization();

            // Map Controllers
            app.MapControllers();

            // Redirect root to Swagger
            app.MapGet("/", () => Results.Redirect("/swagger"))
                .ExcludeFromDescription();

            app.Run();
        }

        private static void ConfigureSwagger(IServiceCollection services)
        {
            services.AddSwaggerGen(c =>
            {
                c.SwaggerDoc("v1", new OpenApiInfo
                {
                    Title = "UmarahBooking API",
                    Version = "v1",
                    Description = "API for Umarah Booking System"
                });

                c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
                {
                    Name = "Authorization",
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "JWT",
                    In = ParameterLocation.Header,
                    Description = "Enter 'Bearer' [space] and then your valid token."
                });

                c.AddSecurityRequirement(new OpenApiSecurityRequirement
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
                        Array.Empty<string>()
                    }
                });
            });
        }

        private static void RegisterServices(IServiceCollection services)
        {
            services.AddScoped<IUnitOfWork, UnitOfWork>();
            services.AddScoped<IHotelService, HotelService>();
            services.AddScoped<IBookingHotelService, BookingHotelService>();
            services.AddScoped<IBookingGroundTransportService, BookingGroundTransportService>();
            services.AddScoped<IBookingInternationalTransportService, BookingInternationalTransportService>();
            services.AddScoped<IInternationalTransportBookingService, InternationationalTransportBookingService>();
            services.AddScoped<IEmailService, EmailService>();
            services.AddScoped<ChatBotService>();
            services.AddSingleton<ChatMemoryService>();
        }

        private static void ConfigureIdentity(IServiceCollection services)
        {
            services.AddIdentity<ApplicationUser, IdentityRole<int>>(options =>
            {
                options.Password.RequireDigit = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireUppercase = true;
                options.Password.RequireNonAlphanumeric = true;
                options.Password.RequiredLength = 8;
                options.User.RequireUniqueEmail = true;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(30);
                options.Lockout.MaxFailedAccessAttempts = 5;
            })
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders();
        }

        private static void ConfigureAuthentication(IServiceCollection services, IConfiguration configuration)
        {
            services.AddAuthentication(options =>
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
                    ValidIssuer = configuration["Jwt:Issuer"],
                    ValidAudience = configuration["Jwt:Audience"],
                    IssuerSigningKey = new SymmetricSecurityKey(
                        Encoding.UTF8.GetBytes(configuration["Jwt:Key"]!)),
                    ClockSkew = TimeSpan.Zero
                };
            });
        }

        private static void ConfigureAuthorization(IServiceCollection services)
        {
            services.AddAuthorization(options =>
            {
                options.AddPolicy("AdminOnly", policy => policy.RequireRole("Admin"));
                options.AddPolicy("UserOnly", policy => policy.RequireRole("User"));
                options.AddPolicy("HotelManagerOnly", policy => policy.RequireRole("HotelManager"));
            });
        }

        private static void ConfigureRateLimiting(IServiceCollection services)
        {
            services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            });
        }

        private static async Task SeedDatabase(WebApplication app)
        {
            using var scope = app.Services.CreateScope();
            var services = scope.ServiceProvider;
            await DatabaseSeeder.SeedDatabase(services);
        }
    }
}

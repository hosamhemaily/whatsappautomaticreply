using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using WhatsAppInbox.Api.Data;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddDbContext<InboxDbContext>(o => o.UseNpgsql(builder.Configuration.GetConnectionString("Inbox")));
builder.Services.AddHttpClient("meta", client => client.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(builder.Configuration["DataProtection:KeysPath"] ?? "/var/lib/whatsapp-inbox-keys"))
    .SetApplicationName("WhatsAppInbox");
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "whatsapp_inbox_session";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Strict;
    o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    o.SlidingExpiration = true;
    o.ExpireTimeSpan = TimeSpan.FromHours(8);
    o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
});
builder.Services.AddAuthorization();
builder.Services.AddCors(o => o.AddPolicy("local-ui", p => p.WithOrigins("http://localhost:4200").AllowAnyHeader().AllowAnyMethod().AllowCredentials()));

var app = builder.Build();
if (app.Environment.IsDevelopment()) app.MapOpenApi();
app.UseCors("local-ui");
app.UseAuthentication();
app.UseAuthorization();

app.MapPost("/api/auth/login", async (LoginRequest request, HttpContext context, IConfiguration cfg) =>
{
    var expected = cfg["Dashboard:Password"];
    if (string.IsNullOrWhiteSpace(expected)) return Results.Problem("Set Dashboard__Password before starting the API.", statusCode: 503);
    var actualBytes = Encoding.UTF8.GetBytes(request.Password ?? "");
    var expectedBytes = Encoding.UTF8.GetBytes(expected);
    if (actualBytes.Length != expectedBytes.Length || !CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes)) return Results.Unauthorized();
    var identity = new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Name, "dashboard-admin")], CookieAuthenticationDefaults.AuthenticationScheme);
    await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new System.Security.Claims.ClaimsPrincipal(identity));
    return Results.NoContent();
}).AllowAnonymous();
app.MapPost("/api/auth/logout", async (HttpContext context) => { await context.SignOutAsync(); return Results.NoContent(); }).RequireAuthorization();
app.MapGet("/api/auth/session", (System.Security.Claims.ClaimsPrincipal user) => Results.Ok(new { authenticated = user.Identity?.IsAuthenticated == true })).RequireAuthorization();

app.MapControllers().RequireAuthorization();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<InboxDbContext>();
    await db.Database.EnsureCreatedAsync();
    // EnsureCreated doesn't evolve an existing database. Create this feature's table separately
    // so users who already have inbox data can add a business profile without resetting the volume.
    await db.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS "BusinessProfiles" (
            "Id" integer PRIMARY KEY,
            "BusinessName" character varying(160) NOT NULL DEFAULT '',
            "BusinessType" character varying(200) NOT NULL DEFAULT '',
            "Services" text NOT NULL DEFAULT '',
            "Pricing" text NOT NULL DEFAULT '',
            "Policies" text NOT NULL DEFAULT '',
            "TrialLink" character varying(1000) NOT NULL DEFAULT '',
            "ReplyLanguage" character varying(32) NOT NULL DEFAULT 'customer',
            "Tone" character varying(80) NOT NULL DEFAULT 'friendly',
            "AdditionalInstructions" text NOT NULL DEFAULT '',
            "CustomerGoals" text NOT NULL DEFAULT '',
            "InformationToCollect" text NOT NULL DEFAULT '',
            "Availability" text NOT NULL DEFAULT '',
            "AfterRequest" text NOT NULL DEFAULT '',
            "UpdatedAt" timestamp with time zone NOT NULL DEFAULT CURRENT_TIMESTAMP
        );
        ALTER TABLE "BusinessProfiles" ADD COLUMN IF NOT EXISTS "CustomerGoals" text NOT NULL DEFAULT '';
        ALTER TABLE "BusinessProfiles" ADD COLUMN IF NOT EXISTS "InformationToCollect" text NOT NULL DEFAULT '';
        ALTER TABLE "BusinessProfiles" ADD COLUMN IF NOT EXISTS "Availability" text NOT NULL DEFAULT '';
        ALTER TABLE "BusinessProfiles" ADD COLUMN IF NOT EXISTS "AfterRequest" text NOT NULL DEFAULT '';
        INSERT INTO "BusinessProfiles" ("Id") VALUES (1) ON CONFLICT ("Id") DO NOTHING;
        """);
    await db.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS "WhatsAppConnections" (
            "Id" uuid PRIMARY KEY,
            "BusinessId" character varying(64) NOT NULL,
            "WabaId" character varying(64) NOT NULL,
            "PhoneNumberId" character varying(64) NOT NULL,
            "DisplayPhoneNumber" character varying(64),
            "EncryptedAccessToken" text NOT NULL,
            "CreatedAt" timestamp with time zone NOT NULL DEFAULT CURRENT_TIMESTAMP
        );
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_WhatsAppConnections_PhoneNumberId" ON "WhatsAppConnections" ("PhoneNumberId");
        """);
}

app.Run();

public sealed record LoginRequest(string? Password);

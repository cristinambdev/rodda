using Business.Services;
using Data.Contexts;
using Data.Entities;
using Data.Repositories;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Rewrite;
using Microsoft.EntityFrameworkCore;
using Presentation.DemoData;
using Presentation.Services;

AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

var seedDemo = args.FirstOrDefault() == "--seed-demo";
if (seedDemo && args.Length != 2)
    throw new ArgumentException("Usage: --seed-demo <directory containing events.json and community.json>");

var builder = WebApplication.CreateBuilder(seedDemo ? [] : args);
builder.Services.AddControllersWithViews();

builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(builder.Configuration.GetConnectionString("SqlConnection")));
builder.Services.AddIdentity<UserEntity, IdentityRole>(x =>
{
    x.User.RequireUniqueEmail = true;
    x.SignIn.RequireConfirmedEmail = false;
    x.SignIn.RequireConfirmedAccount = false;
    x.Password.RequiredLength = 8;
    x.Password.RequireDigit = true;
    x.Password.RequireLowercase = false;
    x.Password.RequireUppercase = false;
    x.Password.RequireNonAlphanumeric = false;
}).AddEntityFrameworkStores<AppDbContext>().AddDefaultTokenProviders();

var googleClientId = builder.Configuration["Authentication:Google:ClientId"];
var googleClientSecret = builder.Configuration["Authentication:Google:ClientSecret"];

// Keep password sign-in available when Google is not configured in this environment.
if (!string.IsNullOrWhiteSpace(googleClientId) && !string.IsNullOrWhiteSpace(googleClientSecret))
{
    builder.Services.AddAuthentication().AddGoogle(options =>
    {
        options.ClientId = googleClientId;
        options.ClientSecret = googleClientSecret;
        options.ClaimActions.MapJsonKey("picture", "picture");
        options.Events.OnRedirectToAuthorizationEndpoint = context =>
        {
            context.Response.Redirect(context.RedirectUri + "&prompt=select_account");
            return Task.CompletedTask;
        };
        options.Events.OnRemoteFailure = context =>
        {
            context.HandleResponse();
            context.Response.Redirect("/auth/sign-in");
            return Task.CompletedTask;
        };
    });
}

builder.Services.ConfigureApplicationCookie(x =>
{
    x.LoginPath = "/auth/sign-in";
    x.AccessDeniedPath = "/auth/sign-in";
    x.Cookie.Name = "Rodda.Auth";
    x.Cookie.Path = "/";
    x.Cookie.HttpOnly = true;
    x.Cookie.IsEssential = true;
    x.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    x.Cookie.SameSite = SameSiteMode.Lax;
    x.ExpireTimeSpan = TimeSpan.FromHours(1);
    x.SlidingExpiration = true;
});

builder.Services.AddScoped<IEventShareLinkRepository, EventShareLinkRepository>();
builder.Services.AddScoped<IEventAttendanceRepository, EventAttendanceRepository>();
builder.Services.AddScoped<IEventChatRepository, EventChatRepository>();
builder.Services.AddScoped<IEventItemAssignmentRepository, EventItemAssignmentRepository>();
builder.Services.AddScoped<IEventItemRepository, EventItemRepository>();
builder.Services.AddScoped<IEventRepository, EventRepository>();
builder.Services.AddScoped<IEventRoleRepository, EventRoleRepository>();
builder.Services.AddScoped<IEventTaskAssignmentRepository, EventTaskAssignmentRepository>();
builder.Services.AddScoped<IEventTaskRepository, EventTaskRepository>();
builder.Services.AddScoped<IUserRepository, UserRepository>();

builder.Services.AddScoped<IEventService, EventService>();
builder.Services.AddScoped<IEventAccessService, EventAccessService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<IEventItemService, EventItemService>();
builder.Services.AddScoped<IEventTaskService, EventTaskService>();
builder.Services.AddSingleton<ImageStorageService>();

var app = builder.Build();

// Import on demand without starting the web server or affecting normal startup.
if (seedDemo)
{
    if (!app.Environment.IsDevelopment())
        throw new InvalidOperationException("Demo data can only be imported in Development.");

    await using var scope = app.Services.CreateAsyncScope();
    await DemoDataSeeder.SeedAsync(scope.ServiceProvider, args[1]);
    return;
}

// In Development, HTTP and HTTPS use different ports — forcing HTTPS drops the auth cookie.
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseRewriter(new RewriteOptions().AddRedirect("^$", "/auth/sign-in"));
app.UseStaticFiles();
app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();
app.MapGet("/health", () => Results.Ok("ok")).AllowAnonymous();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();


app.Run();

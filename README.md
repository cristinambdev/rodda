# Rodda

Rodda is a web app for organizing private events. Hosts can invite guests with a share link, manage attendance and co-hosts, and coordinate items to bring and tasks to do. Guests can track their events and commitments on the home page and use the event chat when it’s enabled.

Rodda uses ASP.NET Core MVC and Razor on .NET 10, with ASP.NET Core Identity for accounts and Entity Framework Core with SQL Server for storage.

## Run locally

You’ll need the .NET 10 SDK and a SQL Server instance. The PowerShell example below uses SQL Server LocalDB on Windows; substitute your own development connection string if you use another instance.

From the repository root:

```powershell
$env:ConnectionStrings__SqlConnection = 'Server=(localdb)\MSSQLLocalDB;Database=Rodda;Integrated Security=True;TrustServerCertificate=True'
dotnet restore BackOffice.sln
dotnet tool install --global dotnet-ef --version 10.0.7
dotnet ef database update --project Data --startup-project Presentation
dotnet dev-certs https --trust
dotnet run --project Presentation --launch-profile https
```

Skip the tool installation if you already have `dotnet-ef` 10.0.7. The migration command applies the schema to the database named in your connection string. A new database starts without sample events.

The HTTPS profile serves the app at `https://localhost:7021`. Create an account with email and password, then create an event from **My Events**.

You can also configure the connection in an ignored local `Presentation/appsettings.json` file using [the example settings](Presentation/dummy.appsettings.json) as a template. The app reads `ConnectionStrings:SqlConnection`; the `dummy.*` files aren’t loaded directly.

### Load the local demo

From the repository root, configure the local connection as above, then run:

```powershell
dotnet run --project Presentation --launch-profile https -- --seed-demo (Resolve-Path .\demodata).Path
```

The command applies migrations, imports `demodata/events.json` and `demodata/community.json`, and exits without starting the web server. The first run prints a generated password for `demo@rodda.example`. Sign in with that account to see the private demo events and the demo Community list. Re-running the import skips existing events and keeps the existing password.

The import places upcoming events on successive days starting tomorrow so they show up on Home. Past dates stay as supplied. Counts in the prototype that have no matching guest, item, or task records are not imported as invented entries.

### Optional: Google sign-in

Set `Authentication__Google__ClientId` and `Authentication__Google__ClientSecret` in the environment that runs the app. In Google Cloud, use an OAuth client of type **Web application** and register `https://localhost:7021/signin-google` as an authorized redirect URI. For another environment, register its exact public origin plus `/signin-google`.

Google sign-in is optional. Email and password sign-in still works without it. Keep real credentials out of version control.

## Project layout

- [`Presentation/`](Presentation/) — MVC controllers, Razor views, and static assets.
- [`Business/`](Business/) — Services for accounts, events, attendance, and guest contributions.
- [`Domain/`](Domain/) — Domain models and enums.
- [`Data/`](Data/) — EF Core entities, repositories, and database migrations.

To build without starting the app, run `dotnet build BackOffice.sln`.

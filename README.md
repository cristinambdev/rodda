# Rodda

[Open the hosted Rodda app](https://rodda-event.onrender.com/)

Rodda is a web app for organizing private events. Hosts can invite guests with a share link, manage attendance and co-hosts, and coordinate items to bring and tasks to do. Guests can track their events and commitments on the home page and use the event chat when it’s enabled.

Rodda uses ASP.NET Core MVC and Razor on .NET 10, with ASP.NET Core Identity for accounts and Entity Framework Core with PostgreSQL for storage.

## Run locally

You’ll need the .NET 10 SDK and a PostgreSQL instance (local PostgreSQL or a cloud database such as Neon). Run the following PowerShell commands from the repository root.

### 1. Configure the database

This example uses a local PostgreSQL instance. Substitute your own development connection string (such as your Neon connection string with `;SSL Mode=Require`) if you use a hosted database.

```powershell
$env:ConnectionStrings__SqlConnection = 'Host=localhost;Port=5432;Database=Rodda;Username=postgres;Password=your_password'
```

Keep using the same terminal for the remaining commands. To save the connection between sessions, set `ConnectionStrings:SqlConnection` in an ignored local `Presentation/appsettings.Development.json` file using [the example settings](Presentation/dummy.appsettings.json) as a template. The app does not load the `dummy.*` files directly.

### 2. Prepare the database

If your database is already set up with the data you want, skip to step 3. Otherwise, choose one of the following options.

**Load the local demo:**

```powershell
dotnet run --project Presentation --launch-profile https -- --seed-demo (Resolve-Path .\demodata).Path
```

The command applies migrations, imports [`demodata/events.json`](demodata/events.json) and [`demodata/community.json`](demodata/community.json), and exits without starting the web server. If `demo@rodda.example` already exists, the import uses that account and leaves its password unchanged. Otherwise, it creates the account and prints a generated password; save it for sign-in. Rerunning the import skips existing events and restores the demo account’s bundled avatar, so there’s no need to re-upload it.

The import schedules upcoming demo events on successive days starting tomorrow and keeps the original dates for past events. It imports the supplied guest, item, and task records; summary counts alone do not create extra records. The app reads the imported records from PostgreSQL, not from the JSON files.

**Start without demo data:**

```powershell
dotnet tool install --global dotnet-ef --version 10.0.7
dotnet ef database update --project Data --startup-project Presentation -- --environment Development
```

Skip the tool installation if you already have `dotnet-ef` 10.0.7. The migration sets up the schema without importing demo records.

### 3. Start the app and open it in your browser

```powershell
dotnet run --project Presentation --launch-profile https
```

Leave the terminal running and open [https://localhost:7021](https://localhost:7021) in your browser. If you loaded the demo, sign in with the demo account's existing or generated password. Otherwise, create an account with email and password, then create an event from **My Events**.

If the browser warns about the local HTTPS certificate, run `dotnet dev-certs https --trust` in another terminal, then reload the page. Press `Ctrl+C` in the app terminal when you want to stop the server.

### Optional: Google sign-in

Set `Authentication__Google__ClientId` and `Authentication__Google__ClientSecret` in the environment that runs the app. In Google Cloud, use an OAuth client of type **Web application** and register the authorized redirect URI for the environment: `https://localhost:7021/signin-google` for local development or `https://rodda-event.onrender.com/signin-google` for Render.

Google sign-in is optional. Email and password sign-in still works without it. Keep real credentials out of version control.

## Image uploads

On Render, set the environment variables `Cloudinary__CloudName`, `Cloudinary__ApiKey`, and `Cloudinary__ApiSecret` using your Cloudinary credentials. With all three set, new avatars and event covers are stored in `rodda/profiles` and `rodda/events`, respectively, and Rodda saves their HTTPS URLs.

If any setting is missing or blank, Rodda stores new uploads in `Presentation/wwwroot/uploads/`. No Cloudinary setup is needed for local development. Existing local uploads aren’t moved automatically and still depend on their original files.

## Project layout

- [`Presentation/`](Presentation/) — MVC controllers, Razor views, and static assets.
- [`Business/`](Business/) — Services for accounts, events, attendance, and guest contributions.
- [`Domain/`](Domain/) — Domain models and enums.
- [`Data/`](Data/) — EF Core entities, repositories, and database migrations.

To build without starting the app, run `dotnet build BackOffice.sln`.

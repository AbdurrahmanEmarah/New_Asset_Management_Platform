// Runs the whole platform locally: PostgreSQL, RabbitMQ, Keycloak, the services, the gateway and the web apps.
// Start it with:  dotnet run --project src/AppHost/Inventra.AppHost
// Keycloak listens on a fixed port (default 18080, because 8080 is often taken). Change it with
//   dotnet run --project src/AppHost/Inventra.AppHost -- --AppHost:KeycloakPort=18081

using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

var keycloakPort = builder.Configuration.GetValue("AppHost:KeycloakPort", 18080);
var adminWebPort = builder.Configuration.GetValue("AppHost:AdminWebPort", 5173);
var clientWebPort = builder.Configuration.GetValue("AppHost:ClientWebPort", 5174);

// Local development only: the same value is in realms/inventra.json (client "access-service").
const string accessServiceSecret = "inventra-dev-access-service-secret";

var postgres = builder.AddPostgres("postgres")
    .WithDataVolume("inventra-postgres")
    .WithArgs("-c", "max_connections=300");

var tenancyDb = postgres.AddDatabase("tenancydb");
var accessDb = postgres.AddDatabase("accessdb");
var catalogDb = postgres.AddDatabase("catalogdb");
var assetsDb = postgres.AddDatabase("assetsdb");
var documentsDb = postgres.AddDatabase("documentsdb");
var workordersDb = postgres.AddDatabase("workordersdb");
var notificationsDb = postgres.AddDatabase("notificationsdb");
var inventoryDb = postgres.AddDatabase("inventorydb");
var searchDb = postgres.AddDatabase("searchdb");
var integrationDb = postgres.AddDatabase("integrationdb");

// File storage for Documents: Azurite (the Azure Storage emulator) locally, Azure Blob in Azure.
var blobs = builder.AddAzureStorage("storage")
    .RunAsEmulator(e => e.WithDataVolume("inventra-azurite"))
    .AddBlobs("documents-blobs");

// Events between services (outbox in each service's database, delivered through RabbitMQ).
var rabbitmq = builder.AddRabbitMQ("rabbitmq")
    .WithDataVolume("inventra-rabbitmq")
    .WithManagementPlugin();

var keycloak = builder.AddKeycloak("keycloak", keycloakPort)
    .WithDataVolume("inventra-keycloak")
    .WithRealmImport("./realms");

var keycloakUrl = keycloak.GetEndpoint("http");
var platformIssuer = ReferenceExpression.Create($"{keycloakUrl}/realms/inventra-platform");
var tenantIssuer = ReferenceExpression.Create($"{keycloakUrl}/realms/inventra");

var tenancy = builder.AddProject<Projects.Inventra_Tenancy>("tenancy")
    .WithReference(tenancyDb).WaitFor(tenancyDb)
    .WithReference(rabbitmq).WaitFor(rabbitmq)
    .WaitFor(keycloak)
    .WithEnvironment("Database__MigrateOnStartup", "true")
    .WithEnvironment("Auth__Platform__Authority", platformIssuer)
    .WithEnvironment("Auth__Platform__RequireHttpsMetadata", "false")
    // Client users read their company's announcements from Tenancy.
    .WithEnvironment("Auth__Tenant__Authority", tenantIssuer)
    .WithEnvironment("Auth__Tenant__RequireHttpsMetadata", "false");

var access = builder.AddProject<Projects.Inventra_Access>("access")
    .WithReference(accessDb).WaitFor(accessDb)
    .WithReference(rabbitmq).WaitFor(rabbitmq)
    .WaitFor(keycloak)
    .WithEnvironment("Database__MigrateOnStartup", "true")
    .WithEnvironment("Auth__Platform__Authority", platformIssuer)
    .WithEnvironment("Auth__Platform__RequireHttpsMetadata", "false")
    .WithEnvironment("Auth__Tenant__Authority", tenantIssuer)
    .WithEnvironment("Auth__Tenant__RequireHttpsMetadata", "false")
    .WithEnvironment("Identity__Keycloak__BaseUrl", keycloakUrl)
    .WithEnvironment("Identity__Keycloak__ClientSecret", accessServiceSecret)
    .WithEnvironment("Access__WebAppUrl", "http://localhost:" + clientWebPort)
    // Locally the login is a superuser, so each connection switches to the restricted role.
    .WithEnvironment("Database__RowSecurityRole", "inventra_app")
    // No email is sent yet, so verification is off locally. Invitation links are shown in the apps, never logged.
    .WithEnvironment("Access__RequireVerifiedEmail", "false");

// Client services: they ask Access who the caller is, so they wait for it. They also check API keys
// with Integration (created first, below), so every later one references it.
IResourceBuilder<ProjectResource>? integration = null;
IResourceBuilder<ProjectResource> ClientService<TProject>(string name, IResourceBuilder<PostgresDatabaseResource> db)
    where TProject : IProjectMetadata, new()
{
    var service = builder.AddProject<TProject>(name)
        .WithReference(db).WaitFor(db)
        .WithReference(rabbitmq).WaitFor(rabbitmq)
        .WithReference(access).WaitFor(access)
        .WithEnvironment("Database__MigrateOnStartup", "true")
        .WithEnvironment("Database__RowSecurityRole", "inventra_app")
        .WithEnvironment("Auth__Platform__Authority", platformIssuer)
        .WithEnvironment("Auth__Platform__RequireHttpsMetadata", "false")
        .WithEnvironment("Auth__Tenant__Authority", tenantIssuer)
        .WithEnvironment("Auth__Tenant__RequireHttpsMetadata", "false");
    return integration is null ? service : service.WithReference(integration);
}

integration = ClientService<Projects.Inventra_Integration>("integration", integrationDb);
access.WithReference(integration);

var catalog = ClientService<Projects.Inventra_Catalog>("catalog", catalogDb);
var assets = ClientService<Projects.Inventra_Assets>("assets", assetsDb);
var documents = ClientService<Projects.Inventra_Documents>("documents", documentsDb)
    .WithReference(assets).WaitFor(assets)
    .WithReference(blobs).WaitFor(blobs);
var workorders = ClientService<Projects.Inventra_WorkOrders>("workorders", workordersDb)
    .WithReference(assets).WaitFor(assets);
var notifications = ClientService<Projects.Inventra_Notifications>("notifications", notificationsDb);
var inventory = ClientService<Projects.Inventra_Inventory>("inventory", inventoryDb)
    .WithReference(workorders).WaitFor(workorders);
var search = ClientService<Projects.Inventra_Search>("search", searchDb);

// The platform console's Health page: Tenancy checks every service and handles their failed messages.
// References only (no WaitFor), because the services start after Tenancy.
foreach (var service in new[] { access, catalog, assets, documents, workorders, notifications, inventory, search, integration })
{
    tenancy.WithReference(service);
}

var gateway = builder.AddProject<Projects.Inventra_Gateway>("gateway")
    .WithReference(tenancy).WaitFor(tenancy)
    .WithReference(access).WaitFor(access)
    .WithReference(catalog).WaitFor(catalog)
    .WithReference(assets).WaitFor(assets)
    .WithReference(documents).WaitFor(documents)
    .WithReference(workorders).WaitFor(workorders)
    .WithReference(notifications).WaitFor(notifications)
    .WithReference(inventory).WaitFor(inventory)
    .WithReference(search).WaitFor(search)
    .WithReference(integration).WaitFor(integration)
    .WithEnvironment("Auth__Platform__Authority", platformIssuer)
    .WithEnvironment("Auth__Platform__RequireHttpsMetadata", "false")
    .WithEnvironment("Auth__Tenant__Authority", tenantIssuer)
    .WithEnvironment("Auth__Tenant__RequireHttpsMetadata", "false")
    .WithEnvironment("Cors__Origins__0", "http://localhost:" + adminWebPort)
    .WithEnvironment("Cors__Origins__1", "http://localhost:" + clientWebPort)
    // The field app's web build (npx expo start --web).
    .WithEnvironment("Cors__Origins__2", "http://localhost:8081")
    .WithExternalHttpEndpoints();

// Both web apps share the web/ folder, so only admin-web runs "npm install". Two installs at
// once in the same folder can clash and leave one app unable to start.
var adminWeb = builder.AddViteApp("admin-web", "../../../web", "dev:admin")
    .WithNpm(install: true)
    .WithEndpoint("http", e => { e.Port = adminWebPort; e.TargetPort = adminWebPort; e.IsProxied = false; })
    .WithEnvironment("VITE_API_URL", gateway.GetEndpoint("http"))
    .WithEnvironment("VITE_OIDC_AUTHORITY", platformIssuer)
    .WithEnvironment("VITE_OIDC_CLIENT_ID", "admin-console")
    .WithEnvironment("VITE_CLIENT_APP_URL", "http://localhost:" + clientWebPort)
    .WaitFor(gateway)
    .WithExternalHttpEndpoints();

builder.AddViteApp("client-web", "../../../web", "dev:client")
    .WithNpm(install: false)
    .WithEndpoint("http", e => { e.Port = clientWebPort; e.TargetPort = clientWebPort; e.IsProxied = false; })
    .WithEnvironment("VITE_API_URL", gateway.GetEndpoint("http"))
    .WithEnvironment("VITE_OIDC_AUTHORITY", tenantIssuer)
    .WithEnvironment("VITE_OIDC_CLIENT_ID", "web-app")
    .WithEnvironment("VITE_SUPPORT_OIDC_AUTHORITY", platformIssuer)
    .WithEnvironment("VITE_SUPPORT_OIDC_CLIENT_ID", "support-web")
    .WaitFor(gateway)
    .WaitFor(adminWeb) // after the shared npm install has finished
    .WithExternalHttpEndpoints();

builder.Build().Run();

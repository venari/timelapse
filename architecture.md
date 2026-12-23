# Architecture

How the timelapse/EnviroEyes system is deployed. The sources are the provisioning scripts in `azure-helpers/`, the CI workflow in `.github/workflows/`, `timelapse.api/Program.cs`, and the device firmware and scripts. For the database schema, see [data-model.md](data-model.md).

## Overview

```mermaid
flowchart LR
    subgraph field["Field devices"]
        esp32["ESP32-S3 envirocam<br/>LilyGO T-SIM7670G / Waveshare<br/>firmware: esp32/envirocam"]
        pi["Raspberry Pi units<br/>PiJuice + SIM7600 HAT<br/>scripts/*.py via systemd"]
    end

    subgraph install["Installer"]
        phone["EnviroCamInstaller<br/>React Native app"]
    end

    subgraph users["People"]
        browser["Web browser"]
        thirdparty["Third-party consumer"]
    end

    subgraph net["Uplink"]
        wifi["Site WiFi"]
        lte["LTE carrier<br/>One NZ APN"]
    end

    subgraph azure["Azure: australiasoutheast"]
        subgraph rg1["Resource group: timelapse"]
            plan1["App Service plan 'timelapse'<br/>Linux F1"]
            app1["Web App timelapse-dev<br/>.NET 10 ASP.NET Core<br/>REST API + Razor Pages + React SPA"]
            pg1[("PostgreSQL Flexible Server 'timelapse'<br/>B1ms, 32 GB, PG 13<br/>db: timelapse-dev")]
            sa1[("Storage account venaritimelapse<br/>container: timelapse")]
            plan1 --- app1
        end
        subgraph rg2["Resource group: enviroeyes-dev"]
            app2["Web App enviroeyes-dev<br/>.NET 8, plan enviroeyes-dev-plan F1"]
            pg2[("PostgreSQL enviroeyes-dev-db<br/>db: enviroeyes-dev")]
            sa2[("Storage enviroeyesdevstorage<br/>container: enviroeyesdevcontainer")]
        end
    end

    subgraph ext["External services"]
        sendgrid["SendGrid<br/>Identity emails"]
        linz["LINZ Basemaps<br/>aerial tiles"]
        osm["OpenStreetMap tiles"]
        ntp["pool.ntp.org"]
        s3[("AWS S3 sediment-p133<br/>ap-southeast-2")]
    end

    subgraph cicd["Build & deploy"]
        gh["GitHub venari/timelapse"]
        gha["GitHub Actions<br/>development_timelapse-dev.yml"]
    end

    esp32 -->|"HTTPS + api-key header<br/>images, telemetry, GPS,<br/>log chunks, core dumps,<br/>config pull"| wifi
    esp32 -.->|"fallback, currently gated by<br/>CELLULAR_UPLINK_ENABLED"| lte
    pi --> lte
    pi --> wifi
    wifi --> app1
    lte --> app1
    lte --> app2
    esp32 -.-> ntp

    phone -->|"HTTP to 192.168.4.1<br/>device setup-AP: WiFi creds, clock"| esp32

    browser -->|"HTTPS, cookie auth"| app1
    browser -->|"image GETs via SAS URI"| sa1
    browser --> linz
    browser --> osm
    thirdparty -->|"latest image JPEG<br/>ThirdPartyApiKeyAuth"| app1

    app1 -->|"EF Core / Npgsql"| pg1
    app1 -->|"block blobs: images<br/>append blobs: device logs"| sa1
    app1 -->|"SendgridAPIKey"| sendgrid
    app1 -->|"external imagery feeds<br/>HTTP GET on a schedule"| extimg["External image sources<br/>webcams, IP camera snapshots"]
    app2 --> pg2
    app2 --> sa2

    gh -->|"push to development"| gha
    gha -->|"dotnet publish + webapps-deploy<br/>publish profile"| app1
    gh -->|"App Service git sync<br/>branch release/zookeeper, manual"| app2

    sa1 -.->|"azure-helpers/copy-from-az-to-s3.sh<br/>manual, per-camera export"| s3
```

## Inside the timelapse-dev Web App

```mermaid
flowchart TB
    req["HTTPS request"] --> routing

    subgraph app["timelapse.api: one App Service process"]
        routing{"Route"}
        routing -->|"/api/*"| ctrl["API controllers<br/>Devices, Telemetry, Image, Log,<br/>Event, Project, Organisation,<br/>Config, Auth"]
        routing -->|"Razor Pages"| razor["Legacy admin UI<br/>DeviceEdit, Map, ImageHistory,<br/>Organisations, Events..."]
        routing -->|"/dashboard, /device, /event,<br/>/telemetry, /image-view, /login"| spa["React SPA<br/>timelapse.web build in<br/>wwwroot/dist (committed)"]
        routing -->|"/swagger"| swag["Swagger UI"]

        ctrl --> auth["Auth: ASP.NET Identity cookie<br/>OR api-key header (devices)<br/>OR third-party key"]
        razor --> auth
        auth --> ef["AppDbContext<br/>EF Core, snake_case"]
        auth --> storage["StorageHelper<br/>Azure.Storage.Blobs"]
        auth --> dus["DeviceUpdateService"]
        auth --> email["EmailSender: SendGrid"]
    end

    ef --> pg[("PostgreSQL")]
    storage --> blob[("Blob container")]
    email --> sg["SendGrid"]
```

## Notes

- **Two separate stacks, built the same way.** Both are created by idempotent `az` CLI scripts, with no Bicep or Terraform:
  - `create-timelapse-dev.sh` builds `timelapse-dev` in RG `timelapse`. The ESP32 firmware uses this one by default (`DEFAULT_API_URL`).
  - `create-enviroeyes-dev.sh` builds `enviroeyes-dev` in RG `enviroeyes-dev`, deployed from the `release/zookeeper` branch. The Pi units point here (`scripts/config.json`).

  Each stack has its own App Service, PostgreSQL server and storage account. The two share only the GitHub repo.
- **One process hosts everything.** The React dashboard is built into `timelapse.api/wwwroot/dist`, and that build is committed. So CI only runs `dotnet publish`: a frontend change has to be rebuilt and committed before it ships.
- **Photo storage.** Photos go to the platform's Azure storage unless the team, project or site has chosen one of the team's own storage locations (`timelapse.api/Storage/`: `IStorageProvider` implementations for S3-compatible services and Azure Blob, registered in `Program.cs`). `ImageStorage` decides where each photo goes at upload and reads it back for the image proxy and event emails, following the image's own record of where it went - so switching storage leaves old photos readable. Credentials are encrypted with Data Protection and checked with a real write, read and delete before they're saved. A failed write to a team's storage is refused (503, so cameras keep the photo and retry) and shown on the team page, never redirected to platform storage. Connections to team storage go through `SafeHttp`, so endpoints on private addresses are refused.
- **Image delivery.** Browsers ask for every photo at `/api/Image/Proxy/{id}`, which checks access and then normally redirects (302) to a short-lived signed read link for that one photo: an S3 presigned URL or an Azure blob SAS. The photo then comes straight from its storage, so its bytes aren't served or billed through App Service. The redirect is `private` and cached for half the link's life (`ImageLinks:LinkMinutes`, default 240), and the photo carries `immutable`, so the image player replays frames from the browser cache. The API streams the photo itself instead when `ImageLinks:Enabled` (or `ImageLinks:Platform`, for platform storage) is false, when a location is set to "Through Envirocam", when credentials can't sign (an Azure container SAS), or when the link isn't https (allowed in Development for emulators). Checking a location's credentials includes fetching a signed link to the test file.
- **External imagery feeds.** The API also fetches photos itself. `ExternalFeedWorker`, a hosted service in the same process, polls each `external_feeds` row on its own interval through an `IImagerySource` (see `timelapse.api/ExternalImagery/ImagerySource.cs` for adding more): `http` fetches an image URL; `web-page` fetches a web page, finds the image with a CSS selector (AngleSharp, page HTML only - no JavaScript) and fetches that through the `http` source, sending any credentials only to the page's own origin. The feed form's Find images picker (`POST /api/ExternalFeeds/FindImages`) lists a page's images with selectors built to survive changing addresses (e.g. `img[src*="snap_c4-"]`, ignoring timestamp-like digit runs). Photos land as ordinary images on the feed's own device row, with privacy masks applied. Outbound connections to private, loopback and link-local addresses are refused (`SafeHttp`). Every request identifies itself with a User-Agent, plus contact details and a `From` header when they are set (`ExternalImagery:UserAgentProduct`, `ContactUrl` and `ContactEmail` in appsettings.json). A feed can also take each photo's time from the date and time burnt into the photo: in-process OCR using PaddleOCR's recognition model through ONNX Runtime (`ExternalImagery/OverlayTime.cs`, model in `ExternalImagery/Ocr/`). Feed credentials are encrypted with ASP.NET Data Protection (see Data Protection keys). F1 has no Always On, so polling stops while the app is unloaded; the `/healthz` ping keeps it loaded.
- **Data Protection keys** (sign-in cookies, Identity tokens, saved feed and storage credentials) live in the environment's storage account, blob `dataprotection/keys.xml`, under the fixed application name `timelapse`. So the deployed app and a local API using the same storage account and database can each read credentials the other saved. Each environment has its own storage account, so its own keys. Anyone who can read that container can decrypt saved credentials. Settings: `DataProtection:KeysInStorage` (default true; false uses the machine's own key folder), `DataProtection:Container`, `DataProtection:ConnectionString` (default `STORAGE_CONNECTION_STRING`), `DataProtection:ApplicationName`.
- **CI/CD:** pushing to `development` makes GitHub Actions deploy to `timelapse-dev` with a publish profile secret. `enviroeyes-dev` instead uses App Service's own git integration, synced by hand. EF migrations aren't run by CI. They're applied by hand with `azure-helpers/database-update-{dev,prod}.sh`.
- **Secrets** are App Service app settings and connection strings: `STORAGE_CONNECTION_STRING`, `SendgridAPIKey`, `LINZApiKey`, `ThirdParty_ApiKey`, `ApiKey`, `DefaultConnection`. Locally they live in `dotnet user-secrets` and `azure-helpers/database-connection-strings.secret.sh`. Key Vault and VNet integration appear in the script but are commented out.
- **Database networking:** public access with two firewall rules. `AccessFromAzure` is `0.0.0.0`, which allows any Azure service. `AccessFromHome` is the IP of whoever last ran the script.
- **Blob storage** holds image JPEGs as block blobs, device log chunks as append blobs (`LogController`), core dumps, and App Service application logs. Browsers load images from it through signed links (see Image delivery). Signing needs the account key in `STORAGE_CONNECTION_STRING`.
- **AWS:** S3 is used only as a manual, one-way export of images for one customer (`copy-from-az-to-s3.sh` to bucket `sediment-p133`). `scripts/tidyS3.sh` reorganises those files into device/year/month/day folders. No AWS service is part of the live system.
- **Not covered:** `timelapse.functions` only exists locally as build output (`bin`/`obj`, with a `ServiceBusConnection` setting), and its source isn't in the repo. So no Azure Functions or Service Bus resource appears above. Add them if they're deployed somewhere.

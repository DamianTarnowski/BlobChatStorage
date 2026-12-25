# Deployment Guide (Production)

**Materiał archiwalny.** Ta notatka dotyczy wcześniejszej wersji. Przed uruchomieniem projektu sprawdź [aktualną instrukcję](../README.pl.md) oraz [zakres testów](TESTING.md).

## Wymagania
- .NET 9 Runtime/SDK
- Reverse proxy (Nginx/Traefik) z TLS
- Trwały storage na pliki (RW)
- Opcjonalnie: Redis, Prometheus, OpenTelemetry Collector, ClamAV

## Konfiguracja (appsettings.Production.json)
```json
{
  "Storage": {
    "Path": "/var/lib/blobchat/storage"
  },
  "SignedUrls": {
    "SecretKeyBase64": "<BASE64_32B>",
    "DefaultTtlSeconds": 300,
    "AllowedDriftSeconds": 30
  },
  "Ephemeral": {
    "EnableDefaultExpiry": false,
    "DefaultTtl": "00:15:00"
  },
  "UploadLimits": {
    "MaxFileSizeBytes": 104857600,
    "AllowedContentTypes": ["image/jpeg","image/png","video/mp4","application/pdf","text/plain"]
  },
  "Redis": {
    "ConnectionString": "",
    "InstanceName": "bcs:"
  },
  "ContentScan": {
    "Enabled": false,
    "Provider": "ClamAV",
    "Command": "clamscan",
    "Args": "--no-summary --stdout \"{file}\"",
    "TimeoutSeconds": 30
  }
}
```

W środowisku ustaw także (jeśli używasz OTLP):
- `OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector:4317`
- `OTEL_SERVICE_NAME=BlobChatStorage.Api`

## Build & Run
```bash
# build
DOTNET_ENV=Production dotnet publish src/BlobChatStorage.Api -c Release -o out

# uruchom (Kestrel)
ASPNETCORE_URLS="http://0.0.0.0:5000" dotnet out/BlobChatStorage.Api.dll
```

## EF Core – migracje (PostgreSQL)
```bash
# dodanie migracji (po zmianach modeli)
dotnet ef migrations add InitIdentityAndStorage -p src/BlobChatStorage.Api -s src/BlobChatStorage.Api

# zastosowanie migracji (zalecane na starcie prod/dev)
dotnet ef database update -p src/BlobChatStorage.Api -s src/BlobChatStorage.Api
```

## Nginx (przykład)
```nginx
server {
    listen 80;
    server_name files.example.com;
    location / {
        proxy_pass http://127.0.0.1:5000;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
    }
}
```

## Prometheus
- Endpoint metryk: `GET /metrics`
- Scrape config:
```yaml
scrape_configs:
- job_name: blobchat
  scrape_interval: 5s
  static_configs:
  - targets: ["files.example.com"]
```

## Redis (opcjonalnie)
- Ustaw `Redis:ConnectionString` aby włączyć single-use tracking signed tokenów (globalnie, współdzielone między instancjami).

## ClamAV (opcjonalnie)
- Ustaw `ContentScan:Enabled=true` i `Provider=ClamAV`.
- Dev-symulacja: `Provider=Simulated` (plik .infected/eicar → kwarantanna).

## Notatki produkcyjne
- Włącz HTTPS (TLS) na proxy
- Ustaw silny `SignedUrls.SecretKeyBase64`
- Zadbaj o backup bazy i storage
- Monitoruj metryki (Prometheus/Grafana)
- Skonfiguruj log rotation



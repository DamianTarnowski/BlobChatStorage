Blob Chat Storage – Dokumentacja

Linki:
- Deployment: docs/DEPLOYMENT.md
- Roadmap: docs/ROADMAP.md
- Production Readiness: docs/PRODUCTION_READINESS.md
- Observability: docs/OBSERVABILITY.md
- Presigned/Signed: docs/SIGNED_UPLOADS.md
- Kolejka w tle: docs/BACKGROUND_QUEUE.md
- Integracja Blazor: docs/BLAZOR_INTEGRATION_GUIDE.md oraz docs/BLAZOR_SIGNALR_EXAMPLE.md

Skrót konfiguracyjny:
- SignedUrls.SecretKeyBase64 – wymagany w produkcji (32B Base64)
- Redis.ConnectionString – opcjonalny (single-use tokeny)
- ContentScan – ClamAV w prod, Simulated w dev (plik .infected/eicar → kwarantanna)
- /metrics – endpoint Prometheus

Start:
dotnet run --project src/BlobChatStorage.Api


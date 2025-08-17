# Kolejka zadań w tle

System asynchronicznych zadań używa `Channel<ProcessingJob>` oraz `BackgroundService` do odciążania operacji długotrwałych.

## Składniki
- `IBackgroundJobQueue` / `BackgroundJobQueue` – interfejs i implementacja kolejki (bounded channel)
- `ProcessingJob` – rekord opisujący zadanie:
  - `BlobId`, `FileName`, `FilePath`, `ContentType`, `ChatId`, `JobType`
- `BackgroundProcessingWorker` – `BackgroundService` pobierający zadania i wykonujący je, korzystając z DI

`ProcessingJobType`:
- `ContentScan` – skan AV (np. ClamAV)
- `CompressionAuto` – automatyczna kompresja (WebP/GZip, logika w `ICompressionService`)
- `VideoTranscoding` – placeholder na przyszłe transkodowanie wideo

## Przepływ
1. Upload (zwykły, presigned lub finalize chunked) po zapisaniu pliku:
   - generuje miniaturki, wysyła notyfikacje SignalR
   - dodaje do kolejki:
     - `ContentScan`
     - `CompressionAuto`
2. `BackgroundProcessingWorker` pobiera joby i wykonuje je w pętli do anulowania (shutdown)

## Konfiguracja i rejestracja
- Rejestracja w DI w `Program.cs`:
  - `AddSingleton<IBackgroundJobQueue, BackgroundJobQueue>()`
  - `AddHostedService<BackgroundProcessingWorker>()`
- Brak dodatkowej konfiguracji – po uruchomieniu API worker startuje automatycznie

## Rozszerzanie
- Dodaj nowe wartości `ProcessingJobType`
- Rozszerz `BackgroundProcessingWorker` o obsługę nowego typu (switch)
- Ewentualnie rozbij na wiele workerów, jeśli potrzebujesz izolacji/resource limitów

## Uwagi produkcyjne
- Obecna implementacja to in-memory kolejka – restart procesu opróżni kolejkę
- Do produkcji rozważ:
  - Durable queue (np. RabbitMQ, Azure Queue, SQS, Redis Streams)
  - Idempotencję i retry (policy jitter/backoff)
  - Metryki i tracing (OpenTelemetry)
  - Izolację CPU/GPU dla transkodowania (oddzielny serwis/worker)

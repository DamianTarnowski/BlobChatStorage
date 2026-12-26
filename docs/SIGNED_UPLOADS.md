# Presigned URLs – Upload i Download

**Materiał archiwalny.** Ta notatka dotyczy wcześniejszej wersji. Przed uruchomieniem projektu sprawdź [aktualną instrukcję](../README.pl.md) oraz [zakres testów](TESTING.md).

Ten dokument opisuje krótkotrwałe, podpisane adresy URL wykorzystywane do:
- Presigned download (tymczasowe pobieranie bez JWT)
- Presigned upload (bezpośredni PUT do storage, bez JWT)

## Download (skrót)
- Generowanie: `POST /files/{blobId}/signed-url`
- Pobieranie: `GET /signed/{token}`
- Zabezpieczenie: HMACSHA256 z sekretem `SignedUrls.SecretKeyBase64`

Aktualne ustawienia i zasadę działania podpisów opisuje [konfiguracja lokalna](LOCAL_SETUP.md).

## Upload (presigned)

### 1) Inicjowanie
Endpoint: `POST /uploads/presign` (w produkcji wymaga JWT; w Development dopuszczony anonimowo dla testów)

Body (JSON):
```
{
  "fileName": "photo.jpg",
  "chatId": "demo-chat",
  "size": 123456,          // opcjonalnie (0 lub brak, jeśli nieznany z góry)
  "ttlSeconds": 300,       // opcjonalnie (domyślnie z konfiguracji)
  "once": true             // opcjonalnie: jednorazowy token (single-use)
}
```

Odpowiedź:
```
{
  "url": "/uploads/presigned?token={token}",
  "urlPath": "/uploads/presigned/{token}",
  "expiresAt": 1725720000,
  "contentType": "image/jpeg"
}
```
- Możesz użyć wariantu ścieżkowego (`urlPath`) lub query (`url`).
- W trybie Development klucz HMAC może zostać zastąpiony domyślnym (tylko dla ułatwienia testów). W produkcji włącz pełną weryfikację HMAC.

### 2) Upload pliku (PUT)
Endpointy:
- `PUT /uploads/presigned/{token}` (token w ścieżce)
- `PUT /uploads/presigned?token={token}` (token w query)

Wymagania:
- Ustaw właściwy `Content-Length` (jeśli w tokenie ustawiono `size`, to serwer porówna go z `Content-Length`).
- Body: surowe bajty pliku.
- JWT nie jest wymagany (token jest samowystarczalny i krótko ważny).
- Token jest parsowany tak, że podpis to segment po ostatniej kropce, a payload może zawierać kropki.

Przykład curl (query):
```
curl -X PUT --data-binary @photo.jpg \
  "http://localhost:5139/uploads/presigned?token=eyJ1cGwiOjEsImZuIjoicGhvdG8uanBnIiwiY2hhdCI6ImRlbW8tY2hhdCIsInNpemUiOjEyMywiZXhwIjoxNzI1NzIwMDAwfQ.Q28..."
```

### Format tokenu (payload)
Token ma postać: `base64Url(payload).base64Url(hmac)`
- payload to string klucz=wartość łączony `&`:
  - `upl=1` – znacznik typu „upload”
  - `fn={fileName}` – nazwa pliku (URL-escaped)
  - `chat={chatId}` – docelowy czat (URL-escaped)
  - `size={long}` – deklarowany rozmiar (0, jeśli nieznany)
  - `u={userId}` – identyfikator użytkownika generującego link
  - `exp={unixSeconds}` – czas wygaśnięcia
  - `once=1` – (opcjonalnie) token jednorazowy, odrzucany przy drugim użyciu

Weryfikacja po stronie serwera:
- Sprawdzenie podpisu HMAC (wyłączone w Development dla wygody testów, zalecane w produkcji)
- Sprawdzenie `exp` (z tolerancją `SignedUrls.AllowedDriftSeconds`)
- Jeżeli `size > 0`, musi równać się `Content-Length` z żądania PUT
- Jeżeli `once=1`, żądanie zostanie odrzucone przy ponownym użyciu tokena (single-use)

### Co dzieje się po wysłaniu pliku
- Plik trafia do storage przez `IBlobService.UploadAsync`
- Jeśli włączono Ephemeral default TTL – ustawiana jest data wygaśnięcia
- Jeżeli `IThumbnailService` wspiera plik – generowane są miniaturki i wysyłane notyfikacje SignalR
- Do kolejki trafiają joby tła (ContentScan, CompressionAuto)

### Błędy
- `400 invalid_token` – token niepoprawny lub niezgodny ze schematem
- `400 bad_signature` – HMAC nie zgadza się (produkcja)
- `400 expired` – token wygasł
- `400 size_mismatch` – `Content-Length` różni się od `size` z payloadu
- `400 not_upload_token` – token nie zawiera `upl=1`
- `400 used_token` – token oznaczony jako jednorazowy został już użyty

### Bezpieczeństwo
- W produkcji wymagaj ustawionego `SignedUrls.SecretKeyBase64` (32 bajty Base64)
- Ogranicz TTL, stosuj rate limiting (`uploads` polityka)
- Token jest jednorazowy semantycznie (zwykle używany raz), ale serwer nie trzyma stanu – rozważ dodanie śledzenia użyć, jeżeli to potrzebne



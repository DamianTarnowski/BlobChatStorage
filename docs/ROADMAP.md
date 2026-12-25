# Blob Chat Storage - Kompletna Wizja Projektu

**Materiał archiwalny.** Ta notatka dotyczy wcześniejszej wersji. Przed uruchomieniem projektu sprawdź [aktualną instrukcję](../README.pl.md) oraz [zakres testów](TESTING.md).

## Dlaczego Własny Serwis Blob to Świetna Decyzja

**Przewaga konkurencyjna** - mamy pełną kontrolę nad optymalizacjami specyficznymi dla aplikacji czatowych.

**Koszt** - Azure Blob może być drogi przy dużym ruchu, a własny serwis skaluje się liniowo z sprzętem.

**Funkcje dedykowane** - możemy dodać funkcje których nie ma w ogólnych rozwiązaniach blob storage.

## Architektura Głównych Komponentów

### Fundament Silnika Przechowywania
- Wrapper systemu plików z własną warstwą indeksowania
- System przechowuje pliki w hierarchicznej strukturze katalogów podzielonych według identyfikatora czata i daty dla optymalnej wydajności I/O
- Magazyn metadanych (SQLite/PostgreSQL) śledzi lokalizacje plików, sumy kontrolne, wzorce dostępu i relacje

### Strategia Organizacji Plików
- Struktura katalogów: `/storage/{rok}/{miesiac}/{dzien}/{idCzatu}/{idPliku}` zapewnia naturalne partycjonowanie
- Automatyczne czyszczenie przez usługi działające w tle archiwizują starsze pliki do tańszych warstw przechowywania
- Równoważenie obciążenia przez wiele węzłów przechowywania z konsystentnym hashowaniem

### Architektura Pipeline Przesyłania
- System przesyłania w kawałkach obsługujący wznowienie przesyłania przez strategię wieloczęściową
- Klient dzieli duże pliki na kawałki (po 4MB każdy), serwer składa je ponownie i waliduje integralność przez sumy kontrolne
- Śledzenie postępu przez tymczasowy magazyn metadanych do zakończenia przesyłania

**Przepływ przesyłania:**
1. **Inicjalizacja przesyłania** - generuj identyfikator przesyłania, zarezerwuj miejsce, zwróć adresy kawałków
2. **Równoległe przesyłanie kawałków** - klienci przesyłają kawałki jednocześnie
3. **Finalizacja przesyłania** - serwer waliduje, łączy, generuje miniaturki
4. **Czyszczenie** - usuń pliki tymczasowe, zaktualizuj indeksy

### Inteligentny Silnik Kompresji
- **Kompresja świadoma treści** oparta na typach plików
- **Obrazy** - automatyczna konwersja do WebP z dostosowaniem jakości
- **Wideo** - transkoduj do zoptymalizowanych formatów z wieloma szybkościami transmisji
- **Dokumenty** - kompresuj PDFy, optymalizuj dokumenty biurowe
- **Pliki tekstowe** - kompresja gzip z deduplikacją

## Optymalizacje Specyficzne dla Czata

### Pipeline Generowania Miniaturek
- Automatyczne tworzenie miniaturek dla treści wizualnej
- Wiele rozmiarów (mały podgląd, średni widok, pełny rozmiar) generowanych przy przesyłaniu
- Obsługa leniwego ładowania - serwuj odpowiedni rozmiar na podstawie obszaru widoku
- Miniaturki wideo - wyodrębnij klatki kluczowe w określonych odstępach

### Integracja z Kontekstem Wiadomości
- Metadane bloba połączone z kontekstem wiadomości - relacje wątków, łańcuchy odpowiedzi, tematy rozmów
- Inteligentne pobieranie z wyprzedzeniem - przewiduj które pliki użytkownik może potrzebować na podstawie przepływu rozmowy
- Buforowanie świadome kontekstu - często używane pliki pozostają gorące w pamięci podręcznej

### Optymalizacja Wzorców Dostępu
- Warstwy przechowywania oparte na popularności - często używane pliki pozostają w szybkim magazynie, zimne pliki przechodzą do wolniejszych/tańszych warstw
- Dystrybucja geograficzna - replikuj popularne pliki do wielu regionów
- Optymalizacja przepustowości - adaptacyjne dostarczanie jakości na podstawie prędkości połączenia

## Bezpieczeństwo i Kontrola Dostępu

### Autoryzacja Oparta na Tokenach
- Tokeny dostępu podobne do JWT z czasem wygaśnięcia per blob
- Uprawnienia z zakresem - czytanie, pisanie, usuwanie per plik lub kanał
- Adresy URL z ograniczonym czasem podobne do tokenów SAS Azure dla tymczasowego dostępu
- Logowanie audytu każdego dostępu do pliku dla zgodności

### Strategia Szyfrowania
- Szyfrowanie w spoczynku używając AES-256 z politykami rotacji kluczy
- Klucze szyfrowania per dzierżawca dla scenariuszy wielodostępnych
- Szyfrowanie w tranzycie przez HTTPS z przypinaniem certyfikatów
- Zarządzanie kluczami przez integrację z bezpiecznym skarbcem kluczy

### Skanowanie Zawartości
- Integracja skanowania wirusów przed przechowywaniem plików
- Egzekwowanie polityk zawartości - wykrywaj nieodpowiednią zawartość, malware, spam
- Walidacja typów plików - sprawdź czy typy MIME pasują do rzeczywistej zawartości pliku
- Limity rozmiarów per typ pliku i per użytkownik/kanał

## Inżynieria Wydajności

### Architektura Buforowania
- **Buforowanie wielopoziomowe:**
  - Pamięć podręczna w pamięci dla gorących metadanych
  - Pamięć podręczna Redis dla lokalizacji plików i wzorców dostępu
  - Pamięć podręczna CDN dla często używanych blobów
- Unieważnianie pamięci podręcznej przez aktualizacje sterowane zdarzeniami
- Wyprzedzające buforowanie oparte na przewidywaniach użycia

### Zarządzanie Połączeniami
- Obsługa HTTP/2 dla multipleksowanych połączeń
- Buforowanie połączeń dla przechowywania backendu
- Połączenia keep-alive dla częstych klientów
- Ograniczanie przepustowości per użytkownik/dzierżawca dla sprawiedliwego użycia
- Limity równoczesnych przesyłań zapobiegające wyczerpaniu zasobów

### Przetwarzanie w Tle
- Przetwarzanie asynchroniczne dla kosztownych operacji - transkodowanie, generowanie miniaturek, skanowanie wirusów
- Kolejki zadań z mechanizmami ponownych prób
- Kolejki priorytetowe - operacje inicjowane przez użytkownika mają wyższy priorytet
- Planowanie zasobów - ciężkie operacje podczas godzin poza szczytem

## Projekt API i Integracja

### Punkty Końcowe REST
- Upload: klasyczny `POST /upload`, chunked (`/chunked/*`) z finalizacją i postępem
- Download: `GET /download/{blobId}` (Range streaming, właściwy Content-Type)
- Miniaturki: pobranie/generowanie/usuwanie
- Signed Download: `POST /files/{blobId}/signed-url` + `GET /signed/{token}` (HMAC, TTL)
- Presigned Upload: `POST /uploads/presign` + `PUT /uploads/presigned/{token}` lub `PUT /uploads/presigned?token=...`
  - Walidacje: sygnatura (prod), `exp`, `size_mismatch`, opcjonalny `once=1` (jednorazowość)
  - Tolerancja kropek w payloadzie (podpis po ostatniej kropce)

### Integracja WebSocket
- Postęp przesyłania w czasie rzeczywistym przez połączenia WebSocket
- Podgląd na żywo - miniaturki dostępne natychmiast po przetworzeniu
- Monitorowanie przepustowości - informacja zwrotna w czasie rzeczywistym dla klientów o prędkościach przesyłania

### Rozwój SDK
- Biblioteki klienckie dla różnych platform - .NET, JavaScript, SDK mobilne
- Logika ponownych prób wbudowana w SDK dla niezawodności
- Wywołania zwrotne postępu i obsługa anulowania
- Automatyczne dzielenie na kawałki ukryte przed programistami

## Wyspecjalizowane Funkcje Czata

### Przechowywanie Świadome Rozmów
- Integracja wątków wiadomości - bloby znają swój kontekst rozmowy
- Wykrywanie powiązanych plików - grupuj pliki z tej samej rozmowy/tematu
- Śledzenie wersji - obsługa zastąpień plików w rozmowach
- Świadomość łańcucha odpowiedzi - pliki dziedziczą kontekst z wiadomości nadrzędnych

### Inteligentna Deduplikacja
- Deduplikacja oparta na zawartości - ten sam plik przesłany wielokrotnie przechowywany raz
- Wykrywanie podobieństwa dla prawie duplikatowych obrazów
- Liczenie referencji - bezpieczne usuwanie gdy nie ma więcej referencji
- Raportowanie oszczędności pamięci - pokaż miejsce zaoszczędzone przez deduplikację

### Zaawansowana Integracja Wyszukiwania
- Wyszukiwanie pełnotekstowe w zawartości dokumentów
- Rozpoznawanie obrazów dla wyszukiwania obrazów według zawartości
- Indeksowanie metadanych - szukaj według typu pliku, rozmiaru, daty przesłania, osoby przesyłającej
- Wyszukiwanie rozmów - znajdź pliki w określonych kontekstach czatu

## Monitorowanie i Analiza

### Analiza Użycia
- Wykorzystanie pamięci per dzierżawca/kanał
- Wzorce dostępu - najpopularniejsze pliki, godziny szczytu użycia
- Metryki wydajności - prędkości przesyłania/pobierania, wskaźniki błędów
- Analiza kosztów - koszty pamięci, użycie przepustowości, koszty przetwarzania

### Monitorowanie Stanu
- Pulpity stanu systemu - miejsce na dysku, użycie pamięci, kolejki przetwarzania
- Śledzenie błędów z automatycznymi alertami
- Monitorowanie wydajności - czasy odpowiedzi, metryki przepustowości
- Planowanie pojemności - prognozy wzrostu, rekomendacje skalowania

## Wdrożenie i Skalowanie

### Wdrożenie w Kontenerach
- Kontenery Docker dla każdego komponentu usługi
- Wdrożenie Kubernetes z politykami auto-skalowania
- Kontrole stanu i sondy gotowości
- Aktualizacje kroczące bez przestojów
- Limity zasobów i konfiguracje jakości usługi

### Elastyczność Backendu Pamięci
- Wymienialne backendy pamięci - lokalny system plików, pamięć sieciowa, pamięć chmurowa jako backup
- Replikacja wieloregionalna dla odzyskiwania po katastrofie
- Strategie backupu - kopie przyrostowe, odzyskiwanie do punktu w czasie
- Narzędzia migracji dla przenoszenia między systemami pamięci

## Podejście do Rozwoju

### Architektura Modularna
- Główny silnik pamięci jako biblioteka podstawowa
- Architektura wtyczek dla niestandardowego przetwarzania - kompresja, skanowanie, analiza
- Projekt sterowany zdarzeniami - komponenty komunikują się przez zdarzenia
- Projekt oparty na interfejsach dla łatwego testowania i mockowania

### Strategia Testowania
- Testy jednostkowe dla logiki głównej
- Testy integracyjne z rzeczywistymi operacjami na plikach
- Testy obciążeniowe dla walidacji wydajności
- Inżynieria chaosu - testuj scenariusze awarii
- Testy bezpieczeństwa - testy penetracyjne, skanowanie podatności

## Następne Iteracje (Plan)

1. Wznowienie przerwanych uploadów: probe nextChunk, pamięć potwierdzonych chunków
2. Transkodowanie wideo (ffmpeg) + adaptive bitrate; miniatury klatek
3. Szyfrowanie AES-256 at-rest + rotacja kluczy (AesGcm z jawnie ustawionym tag size)
4. Redis cache + CDN + ETag/If-None-Match; cache dla miniaturek/signed
5. Deduplikacja i skanowanie AV (ClamAV) + kwarantanna
6. Ephemeral/Stories: TTL per blob, view-once (spójne z `once=1` w linkach), cleanup harmonogramem
7. Dev fallback dla presigned PUT przez JWT + `fn`/`chat` (tylko Development)

## Zrobione (ostatnie zmiany)

- Presigned PUT: routing `/{token}` (bez catch-all), lepsze rozdzielenie wariantu query
- Parsowanie tokenów: podpis po ostatniej kropce (payload może zawierać kropki)
- Optional single-use (`once=1`) – śledzenie użyć w pamięci (Development)
- Pobieranie: poprawny Content-Type + Range streaming
- Miniaturki: usuwanie EXIF, stałe rozmiary Small/Medium/Large

---

**Ten niestandardowy serwis blob da nam ogromną przewagę konkurencyjną - wydajność zoptymalizowaną dla przypadków użycia czata, znaczne oszczędności kosztów vs dostawcy chmury, i unikalne funkcje których nie ma w ogólnych rozwiązaniach.**
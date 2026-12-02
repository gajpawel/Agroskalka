# Agroskałka — System sprzedaży biletów wstępu

Aplikacja webowa wspierająca proces rezerwacji oraz zakupu biletów do wiejskiego parku rozrywki **Agroskałka**. Projekt oparty jest o **ASP.NET Core 8** (Razor Pages / Web API) oraz bazę danych **PostgreSQL** z **Entity Framework Core**. Interfejs korzysta z **Tailwind CSS**, uwierzytelnianie SSO zapewnia **Keycloak (OIDC)**, a płatności online obsługuje **Stripe**.

---

## 1. Wymagania wstępne

Aplikację można uruchomić w jednym z dwóch trybów — w zależności od tego, czy chcesz ją tylko przetestować, czy rozwijać kod.

### Tryb A: Kontenerowy (Docker — zalecany do testów)
Cały stos (aplikacja webowa, PostgreSQL, Keycloak, Mailpit, Stripe CLI) działa w kontenerach.
* [Docker Desktop](https://www.docker.com/products/docker-desktop/)

*(Nie trzeba instalować .NET SDK, Node.js, PostgreSQL ani Stripe CLI).*

### Tryb B: Deweloperski (lokalny — do edycji kodu)
Infrastruktura działa w Dockerze, a aplikacja ASP.NET Core i kompilator Tailwind CSS uruchamiane są natywnie z obsługą hot-reload.
* [Docker Desktop](https://www.docker.com/products/docker-desktop/)
* [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
* [Node.js](https://nodejs.org/) (wersja LTS — do kompilacji Tailwind CSS)
* IDE: Visual Studio 2022 / JetBrains Rider / VS Code (opcjonalnie)

---

## 2. Konfiguracja pliku `.env` (wspólna przed pierwszym startem)

> **Uwaga:** Plik `.env` jest ignorowany przez Git i nie trafia do repozytorium.

W katalogu głównym projektu (obok `Agroskalka.csproj` i `docker-compose.yaml`) utwórz plik `.env` na podstawie `.env.example`:

```env
# Baza danych PostgreSQL (uruchamiana w Dockerze)
DB_HOST=localhost
DB_PORT=5432
DB_NAME=agroskalka
DB_USER=postgres
DB_PASSWORD=twoje_haslo_do_bazy

# Cloudflare Turnstile (CAPTCHA)
CAPTCHA__ENABLED=true
CAPTCHA__SITEKEY=klucz_publiczny_Cloudflare_Turnstile
CAPTCHA__SECRETKEY=klucz_prywatny_Cloudflare_Turnstile

# Bramka płatności Stripe (tryb testowy)
STRIPE_SECRET_KEY=sk_test_...
STRIPE_PUBLISHABLE_KEY=pk_test_...
# Zostaw puste przy pierwszym uruchomieniu — uzupełnisz po starcie kontenera stripe-cli (patrz sekcja 3)
STRIPE_WEBHOOK_SECRET=

# Adres aplikacji
# Tryb kontenerowy (Docker): http://localhost:5000
# Tryb deweloperski (.bat):  https://localhost:7251
APP_URL=http://localhost:5000

# Odkomentuj poniższą linię WYŁĄCZNIE w trybie deweloperskim (lokalne dotnet watch):
# STRIPE_FORWARD_URL=https://host.docker.internal:7251/api/webhooks/stripe

# Integracja OIDC (Keycloak)
OIDC_AUTHORITY=http://localhost:8080/realms/agroskalka
OIDC_CLIENT_ID=agroskalka-web
OIDC_CLIENT_SECRET=wygenerowany_losowy_sekret

# Panel administracyjny Keycloak (http://localhost:8080)
KC_BOOTSTRAP_ADMIN_USERNAME=admin
KC_BOOTSTRAP_ADMIN_PASSWORD=admin

# Login (e-mail) konta testowego administratora aplikacji w Keycloak
KC_TEST_ADMIN_USERNAME=admin@agroskalka.pl
# Początkowe dane logowania na lokalne konto administratora
LOCAL_TEST_ADMIN_USERNAME=admin.local@agroskalka.pl
LOCAL_TEST_ADMIN_PASSWORD=administrator
```

### Jak uzupełnić klucze przed uruchomieniem

1. **CAPTCHA (Cloudflare Turnstile):** Utwórz widget w panelu Cloudflare Turnstile i podmień `SITEKEY` oraz `SECRETKEY`.
2. **Stripe (`STRIPE_SECRET_KEY` i `STRIPE_PUBLISHABLE_KEY`):**
    * Zaloguj się do [Stripe Dashboard](https://dashboard.stripe.com/test/apikeys), włącz **Test mode** i skopiuj `Secret key` (`sk_test_...`) oraz `Publishable key` (`pk_test_...`).
    * W **Settings → Payment methods** włącz **Cards**, **BLIK** oraz **Przelewy24**.
    * Pole `STRIPE_WEBHOOK_SECRET` na tym etapie zostaw puste — klucz `whsec_...` wygeneruje się dopiero po uruchomieniu kontenera `stripe-cli`.
3. **Keycloak (`OIDC_CLIENT_SECRET`):** wygeneruj losowy 32-bajtowy ciąg i wklej do `.env`:
    * **PowerShell:**
      ```powershell
      [byte[]]$b = [byte[]]::new(32); [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); ([BitConverter]::ToString($b) -replace '-','').ToLower()
      ```
    * **Bash / Linux / macOS:**
      ```bash
      openssl rand -hex 32
      ```

---

## 3. Uruchomienie i konfiguracja `STRIPE_WEBHOOK_SECRET`

Klucz `STRIPE_WEBHOOK_SECRET` (`whsec_...`) jest generowany dynamicznie przez kontener `agroskalka-stripe` dla danego komputera, dlatego najpierw uruchamiasz kontenery, potem odczytujesz klucz z logów i na końcu odświeżasz aplikację.

### Tryb A: Pełne uruchomienie w kontenerach (dla testerów)

1. Upewnij się, że **Docker Desktop** jest włączony, w `.env` masz `APP_URL=http://localhost:5000`, a `STRIPE_FORWARD_URL` jest zakomentowane.
2. Zbuduj i uruchom wszystkie kontenery:
   ```powershell
   docker compose up -d --build
   ```
   *(Pierwsze uruchomienie buduje Tailwind CSS, publikuje aplikację .NET, importuje realm Keycloaka oraz automatycznie nakłada migracje i seed bazy danych).*
3. Odczytaj wygenerowany sekret webhooka z logów kontenera Stripe:
   ```powershell
   docker logs agroskalka-stripe
   ```
   W wypisanych logach znajdź frazę `Your webhook signing secret is whsec_...` i skopiuj cały klucz `whsec_...`.
4. Wklej skopiowany klucz do `.env` jako `STRIPE_WEBHOOK_SECRET=whsec_...` i zapisz plik.
5. Odtwórz sam kontener aplikacji, aby wczytał nowy klucz z `.env` *(zwykły `docker compose restart` nie przeładowuje zmiennych z `.env`)*:
   ```powershell
   docker compose up -d --force-recreate web
   ```
6. Otwórz aplikację pod adresem **http://localhost:5000**.

---

### Tryb B: Uruchomienie deweloperskie (lokalne)

1. W pliku `.env` ustaw wartości pod lokalne uruchomienie:
   ```env
   APP_URL=https://localhost:7251
   STRIPE_FORWARD_URL=https://host.docker.internal:7251/api/webhooks/stripe
   ```
   *(Jeśli wcześniej uruchamiałeś projekt w trybie kontenerowym na porcie `5000`, zresetuj wolumeny komendą `docker compose down -v`, aby Keycloak ponownie zaimportował `APP_URL`).*
2. Przywróć zależności projektu (jednorazowo po sklonowaniu):
   ```powershell
   dotnet restore
   npm install
   ```
3. Uruchom same kontenery infrastruktury (bez kontenera `web`):
   ```powershell
   docker compose up -d db keycloak mailpit stripe-cli
   ```
4. Odczytaj klucz webhooka i wklej go do `.env` jako `STRIPE_WEBHOOK_SECRET`:
   ```powershell
   docker logs agroskalka-stripe
   ```
5. Uruchom aplikację skryptem **`.\start.bat`** (odpala Tailwind `--watch` oraz `dotnet watch` z automatycznym wczytaniem `.env`) albo uruchom projekt z IDE (Visual Studio / Rider).
6. Otwórz aplikację pod adresem **https://localhost:7251**.

*(Jeśli zmienisz `STRIPE_WEBHOOK_SECRET` w trakcie działania aplikacji lokalnej, po prostu zatrzymaj `dotnet watch` i uruchom go ponownie).*

---

## 4. Adresy usług i dane testowe

| Usługa | Adres | Uwagi |
| --- | --- | --- |
| **Agroskałka (Tryb A — Docker)** | http://localhost:5000 | Główny adres dla testerów |
| **Agroskałka (Tryb B — Dev)** | https://localhost:7251 | Lokalny `dotnet watch` |
| **Panel administracyjny Keycloak** | http://localhost:8080 | Login/hasło z `KC_BOOTSTRAP_ADMIN_*` w `.env` |
| **Skrzynka pocztowa (Mailpit)** | http://localhost:8025 | Przechwytuje wszystkie maile (m.in. weryfikację e-maila z Keycloaka) |

* **Testowa karta Stripe:** numer `4242 4242 4242 4242`, dowolna przyszła data ważności i dowolny 3-cyfrowy kod CVC.

### Domyślne konta administratora

| Typ konta | Login (E-mail) | Hasło początkowe | Uwagi |
| --- | --- | --- | --- |
| **Lokalne (ASP.NET Identity)** | `admin.local@agroskalka.pl` *(lub wartośc `LOCAL_TEST_ADMIN_USERNAME`)* | `administrator` *(lub wartość `LOCAL_TEST_ADMIN_PASSWORD`)* | Logowanie przez standardowy formularz aplikacji |
| **Zewnętrzne (Keycloak SSO)** | `admin@agroskalka.pl` *(lub wartość `KC_TEST_ADMIN_USERNAME`)* | `administrator` | Logowanie przyciskiem **Zaloguj przez Keycloak**; przy pierwszym logowaniu wymuszona zmiana hasła (min. 12 znaków) |

---

## 5. Zarządzanie kontenerami i resetowanie środowiska

* **Zatrzymanie kontenerów (bez utraty danych w bazie):**
  ```powershell
  docker compose down
  ```
* **Przeładowanie zmiennych z `.env` (np. zmiana `STRIPE_WEBHOOK_SECRET` lub kluczy CAPTCHA):**
  ```powershell
  docker compose up -d --force-recreate web
  ```
* **Pełny reset środowiska (czyszczenie bazy danych i ponowny import Keycloaka):**
  Wymagany po zmianie `APP_URL`, `OIDC_CLIENT_SECRET`, `DB_PASSWORD` lub przy przełączaniu się między Trybem A (`5000`) i Trybem B (`7251`), ponieważ Keycloak importuje `agroskalka-realm.json` wyłącznie przy pustym wolumenie:
  ```powershell
  docker compose down -v
  docker compose up -d --build
  ```
  *(Po pełnym resecie sprawdź ponownie `docker logs agroskalka-stripe` — jeśli klucz `whsec_...` uległ zmianie, zaktualizuj go w `.env` i wykonaj `docker compose up -d --force-recreate web`).*

---

## Dokumentacja MFA i KDR

Opis zmian, ograniczenia i scenariusze testowe: [MFA i zniżka KDR](Docs/MFA_KDR_implementacja_i_testy.md).
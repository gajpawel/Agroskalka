# Agroskałka – MFA i zniżka KDR

**Stan źródeł:** commit `27e0b44` (`master`).
**Status:** poprawki przygotowane; integracyjne testy ASP.NET, PostgreSQL, Stripe i Keycloak muszą zostać wykonane lokalnie.

## 1. Zakup biletu ze zniżką KDR

Według wymagań funkcjonalnych klient może **opcjonalnie** zaznaczyć **5% zniżki Karty Dużej Rodziny**. Użytkownik wybiera datę, liczbę osób i kategorie. Nowy checkbox `UseKdrDiscount` oznacza deklarację uprawnienia do KDR, a nie weryfikację numeru KDR w zewnętrznym rejestrze. Obsługa może poprosić o okazanie dokumentu przy wejściu — zasadę trzeba potwierdzić z zespołem.

- Rabat obejmuje sumę płatnych biletów (dziecko, dorosły, senior). Bilety dla dzieci do 90 cm są bezpłatne.
- Backend zawsze pobiera obowiązujący cennik i oblicza cenę. Nie przyjmuje ceny wpisanej przez klienta.
- Rabat = zaokrąglone do dwóch miejsc `cena_bazowa * 5 / 100` (zaokrąglenie połówek od zera). `Ticket.Price` to kwota po rabacie, a `Ticket.HasDiscount` zapisuje wybór klienta.
- Stripe Checkout dostaje `Ticket.Price` w groszach. Webhook porównuje kwotę i walutę (`PLN`) sesji Stripe przed oznaczeniem biletu jako opłacony.
- Dozwolone są daty bieżące i przyszłe; liczba gości nie może być ujemna ani przekraczać 100. Wymagany jest co najmniej jeden płatny bilet.
- `Ticket.HasDiscount` i `Ticket.Price` zachowują informację o zastosowaniu rabatu oraz cenie końcowej.
- Administrator określa `Tariff.KdrDiscountPercent` (0–99%) przy tworzeniu nowego cennika. Domyślnie 5%; wartość obowiązuje od daty cennika i może różnić się między cennikami.
- Potrzebna jest migracja dodająca kolumnę `tariffs.kdr_discount_percent` z wartością domyślną 5 dla istniejących rekordów.
- Formularz prezentuje procent przypisany do cennika na dzień wizyty; serwer oblicza rabat z tego samego rekordu, bez przyjmowania procentu z przeglądarki.

## 2. MFA dla kont lokalnych Identity

- Aktywacja TOTP przez QR `otpauth://` i Google/Microsoft Authenticator, wystawca `Agroskalka`.
- Po haśle wymagany kod TOTP; alternatywnie można użyć jednorazowego kodu odzyskiwania.
- Po każdej aktywacji MFA generowany jest nowy zestaw dziesięciu kodów odzyskiwania, unieważniający poprzedni. Po zresetowaniu klucza trzeba ponownie sparować telefon.
- Obie strony drugiego etapu (`LoginWith2fa` i `LoginWithRecoveryCode`) objęte są polityką limitowania prób `mfa`.
- Polskie błędy dla aktywacji, wyłączenia MFA, generowania kodów i logowania kodem odzyskiwania.

**WAŻNE – konta zewnętrzne:** w aktualnym `ExternalAuthController.KeycloakCallback` wywoływane jest `SignInWithClaimsAsync`, a przy migracji konta lokalnego kod usuwa jego lokalne MFA. Zatem lokalna weryfikacja TOTP **nie jest wymuszana** dla logowań OIDC. Jeżeli wymagane jest MFA także przez Keycloak, należy włączyć odpowiedni flow OTP w Keycloak i przetestować go z osobą odpowiedzialną za OIDC. Bez tego nie wolno określać całego systemu jako „100% zabezpieczony MFA”.

## 3. Scenariusze testowe KDR

| ID | Test | Wynik oczekiwany | Status |
|---|---|---|---|
| KDR-01 | Cena 100,00 zł bez KDR | `Ticket.Price = 100.00`, `HasDiscount = false`, Stripe 10000 groszy | Do testu |
| KDR-02 | Cena 100,00 zł z KDR | `Ticket.Price = 95.00`, `HasDiscount = true`, Stripe 9500 groszy | Do testu |
| KDR-03 | Kilka kategorii + bezpłatne dziecko | Rabat od płatnych kategorii | Do testu |
| KDR-04 | Dzień zamknięcia lub brak taryfy | Odmowa zakupu | Do testu |
| KDR-05 | POST z liczbą ujemną/ponad 100 osób | Odmowa i brak sesji Stripe | Do testu |
| KDR-06 | Data z przeszłości | Odmowa | Do testu |
| KDR-07 | Udana płatność Stripe w test mode | Webhook opłaca bilet, prawidłowa kwota i waluta | Do testu |
| KDR-08 | Anulowana płatność | Bilet nie zostaje opłacony | Do testu |
| KDR-09 | Webhook ponownie wysłany | Brak niepożądanego efektu | Do testu |
| KDR-10 | Niezgodna kwota webhooka | Bilet pozostaje nieopłacony | Do testu |
| KDR-11 | Nowy cennik z KDR 10% i zakup biletu za 100 zł | Formularz 90,00 zł, Stripe 9000 groszy, bilet 90,00 zł | Do testu |
| KDR-12 | Cennik z KDR 0% | Brak rabatu, `HasDiscount = false` | Do testu |
| KDR-13 | Administrator wpisuje -1% lub 100% | Walidacja odrzuca ustawienie | Do testu |

**Zaokrąglenie:** 0,10 zł z KDR → rabat 0,01 zł → 0,09 zł; 100 zł z KDR → rabat 5 zł → 95 zł.

## 4. Scenariusze testowe MFA

| ID | Test | Wynik oczekiwany | Status |
|---|---|---|---|
| MFA-01 | Sparowanie QR i poprawny TOTP | 2FA aktywne, nowe kody odzyskiwania | Wcześniej sprawdzone; powtórzyć |
| MFA-02 | Hasło + poprawny TOTP | Zalogowanie | Wcześniej sprawdzone; powtórzyć |
| MFA-03 | Błędny TOTP | Odmowa z polskim błędem | Do testu |
| MFA-04 | Ponad 5 prób TOTP w ciągu minuty z jednego IP | HTTP 429 | Do testu |
| MFA-05 | Kod odzyskiwania | Zalogowanie | Wcześniej sprawdzone; powtórzyć |
| MFA-06 | Ponowne użycie wykorzystanego kodu | Odmowa | Do testu |
| MFA-07 | Ponad 5 prób kodu odzyskiwania w ciągu minuty | HTTP 429 | Do testu |
| MFA-08 | Wyłączenie i ponowna aktywacja MFA | Nowe 10 kodów; starsze nieważne | Do testu |
| MFA-09 | Reset klucza Authenticatora | Stare kody TOTP już nie działają | Do testu |
| MFA-10 | Zapamiętaj urządzenie → zapomnij przeglądarkę | Ponowne żądanie TOTP | Do testu |
| MFA-11 | Uwierzytelnienie przez Keycloak | Oddzielny MFA w Keycloak lub jawnie opisane ograniczenie | Do uzgodnienia z właścicielem OIDC |

## 5. Przed wdrożeniem na `master`

```powershell
git status -sb
dotnet restore
npm.cmd install
dotnet build
# Po skonfigurowaniu Stripe test mode, PostgreSQL i konta testowego:
dotnet run
```

Testy ręczne przeprowadzać na **testowym** środowisku Stripe. Nie publikować `.env`, kluczy TOTP, QR, kodów odzyskiwania ani sekretów Stripe. Nie używać `git push --force`.

## 6. Decyzje do uzgodnienia w zespole

1. Czy KDR to jedynie deklaracja na formularzu + kontrola przy wejściu, czy potrzebna jest odrębna weryfikacja dokumentu?
2. Czy wymagana jest dodatkowa konfiguracja MFA dla kont Keycloak? Jeżeli tak, to jest konfiguracja Keycloak, a nie ASP.NET Identity.
3. Czy limit 100 osób na zakup odpowiada zasadom parku?

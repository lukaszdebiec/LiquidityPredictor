# Global Liquidity Predictor (.NET 9 Native AOT)

Natywny port projektu w **C# / .NET 9 Native AOT** przeznaczony na **Google Cloud Run** (`us-east1`, `256Mi` RAM, `--min-instances=0`, koszt **\$0.00/mies.** w Always Free Tier).

## Główne cechy implementacji Native AOT

- **Minimal API (`WebApplication.CreateSlimBuilder`) + `PublishAot=true`:** czas startu ~50–150 ms, niskie zużycie pamięci (~50–90 MB RSS).
- **Zero refleksji JSON:** pełna serializacja i deserializacja przez `System.Text.Json` Source Generators ([AppJsonContext.cs](src/LiquidityPredictor/Json/AppJsonContext.cs)).
- **Wykresy bez zależności od `fontconfig`:** bezpośredni **SkiaSharp 3** (`SkiaSharp.NativeAssets.Linux.NoDependencies`) z osadzonymi jako `EmbeddedResource` fontami `DejaVuSans` w [ChartBuilder.cs](src/LiquidityPredictor/Services/ChartBuilder.cs).
- **Matematyka w czystym C#:** identyczny algorytm jak w wersji Python (wyrównanie `ffill`, konwersje G3 do USD, `Net Treasury Issuance` z uwzględnieniem `reopening` i SOMA, kotwica `QRA_TGA_TARGET_B=auto`, model TGA/CB/RRP, DFT + regresja grzbietowa Ridge rozwiązywana eliminacją Gaussa) w [LiquidityModel.cs](src/LiquidityPredictor/Services/LiquidityModel.cs).

---

## 1. Uruchomienie i testy lokalne

### Testy jednostkowe (offline)

```bash
dotnet test LiquidityPredictor.sln -v normal
```

### Lokalny Dry-Run (zapis PNG bez wysyłki na Telegrama)

Skopiuj `.env.example` do `.env`, wpisz `FRED_API_KEY`, a następnie uruchom:

```bash
dotnet run --project src/LiquidityPredictor/LiquidityPredictor.csproj -- --dry-run
```

Wygeneruje się plik `liquidity_forecast.png`, a podsumowanie JSON pojawi się w konsoli.

### Lokalna kompilacja Native AOT (Windows)

```bash
dotnet publish src/LiquidityPredictor/LiquidityPredictor.csproj -c Release -r win-x64 -o ./publish
```

---

## 2. Wdrożenie na Google Cloud Run (Always Free Tier, `us-east1`)

Ponieważ `PublishAot=true` kompiluje natywny plik binarny ELF x64 dla Linuksa, wdrożenie odbywa się przez **Cloud Build + Cloud Run** z użyciem dołączonego [Dockerfile](Dockerfile) (`sdk:9.0` → `runtime-deps:9.0-noble-chiseled-extra`).

### Krok 1: Włącz API i utwórz konto serwisowe dla Cloud Scheduler

```bash
export PROJECT_ID="twoj-gcp-project-id"
export REGION="us-east1"
export SERVICE_NAME="liquidity-predictor-aot"
export SCHEDULER_SA="liquidity-scheduler-sa"

gcloud config set project "$PROJECT_ID"

gcloud services enable \
  run.googleapis.com \
  cloudbuild.googleapis.com \
  cloudscheduler.googleapis.com \
  artifactregistry.googleapis.com

gcloud iam service-accounts create "$SCHEDULER_SA" \
  --display-name="Liquidity Predictor Scheduler Invoker"
```

### Krok 2: Zbuduj obraz kontenerowy i wdróż usługę Cloud Run

```bash
gcloud run deploy "$SERVICE_NAME" \
  --source=. \
  --region="$REGION" \
  --no-allow-unauthenticated \
  --memory=256Mi \
  --cpu=1 \
  --timeout=60s \
  --min-instances=0 \
  --max-instances=1 \
  --set-env-vars="FRED_API_KEY=TWÓJ_FRED_KEY,TELEGRAM_BOT_TOKEN=TWÓJ_BOT_TOKEN,TELEGRAM_CHAT_ID=TWÓJ_CHAT_ID,FORECAST_DAYS=45,CHART_LOOKBACK_DAYS=180,QRA_TGA_TARGET_B=auto,DRY_RUN=false"
```

> **Wskazówka:** Aby ręcznie nadpisać kotwicę QRA TGA po nowym komunikacie US Treasury, zmień `QRA_TGA_TARGET_B=850`.

### Krok 3: Uprawnienia OIDC i harmonogram `22:00 UTC`

```bash
SERVICE_URL=$(gcloud run services describe "$SERVICE_NAME" --region="$REGION" --format="value(status.url)")
SA_EMAIL="${SCHEDULER_SA}@${PROJECT_ID}.iam.gserviceaccount.com"

gcloud run services add-iam-policy-binding "$SERVICE_NAME" \
  --region="$REGION" \
  --member="serviceAccount:${SA_EMAIL}" \
  --role="roles/run.invoker"

gcloud scheduler jobs create http liquidity-aot-daily-job \
  --location="$REGION" \
  --schedule="0 22 * * *" \
  --time-zone="Etc/UTC" \
  --uri="$SERVICE_URL" \
  --http-method=POST \
  --oidc-service-account-email="$SA_EMAIL" \
  --oidc-token-audience="$SERVICE_URL"
```

### Krok 4: Ręczne wywołanie testowe

```bash
gcloud scheduler jobs run liquidity-aot-daily-job --location="$REGION"
```

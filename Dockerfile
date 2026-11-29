# Stage 1: Native AOT Compilation
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

RUN apt-get update \
    && apt-get install -y --no-install-recommends clang zlib1g-dev \
    && rm -rf /var/lib/apt/lists/*

COPY src/LiquidityPredictor/LiquidityPredictor.csproj src/LiquidityPredictor/
RUN dotnet restore src/LiquidityPredictor/LiquidityPredictor.csproj -r linux-x64

COPY src/ src/
RUN dotnet publish src/LiquidityPredictor/LiquidityPredictor.csproj \
    -c Release \
    -r linux-x64 \
    -o /app/publish

# Stage 2: Minimal Chiseled Runtime (includes libstdc++ & zlib for SkiaSharp + Native AOT)
FROM mcr.microsoft.com/dotnet/runtime-deps:9.0-noble-chiseled-extra AS final
WORKDIR /app

COPY --from=build /app/publish/ .

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["./LiquidityPredictor"]

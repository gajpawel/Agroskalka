# 1. Kompilacja i minifikacja Tailwind CSS
FROM node:22-alpine AS css-build
WORKDIR /src
COPY . .
RUN if [ -f package-lock.json ]; then npm ci; elif [ -f package.json ]; then npm install; fi \
    && npx --yes @tailwindcss/cli -i ./wwwroot/css/app.css -o ./wwwroot/css/site.css --minify

# 2. Budowanie aplikacji ASP.NET Core w trybie Release
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY *.csproj ./
RUN dotnet restore
COPY . .
COPY --from=css-build /src/wwwroot/css/site.css ./wwwroot/css/site.css
RUN dotnet publish Agroskalka.csproj -c Release -o /app/publish /p:UseAppHost=false /p:SkipTailwindBuild=true

# 3. Lekki obraz uruchomieniowy
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app

# Katalog na klucze sesji (DataProtection), żeby użytkownicy nie byli wylogowywani po restarcie kontenera
USER root
RUN mkdir -p /home/app/.aspnet/DataProtection-Keys && chown -R app:app /home/app/.aspnet
USER app

COPY --from=build /app/publish .
EXPOSE 8080
ENTRYPOINT ["dotnet", "Agroskalka.dll"]
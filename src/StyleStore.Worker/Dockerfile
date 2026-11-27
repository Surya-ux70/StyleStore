# Build from the repository root:  docker build -f src/StyleStore.Worker/Dockerfile -t stylestore-worker .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props .
COPY src/ src/
RUN dotnet publish src/StyleStore.Worker/StyleStore.Worker.csproj -c Release -o /app --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8081
USER $APP_UID
ENTRYPOINT ["dotnet", "StyleStore.Worker.dll"]

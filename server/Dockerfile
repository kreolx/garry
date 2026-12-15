FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json Directory.Build.props NuGet.Config ./
COPY server/Hogsmeade.Contracts/Hogsmeade.Contracts.csproj server/Hogsmeade.Contracts/
COPY server/Hogsmeade.Server/Hogsmeade.Server.csproj server/Hogsmeade.Server/
COPY shared/proto/game.proto shared/proto/
RUN dotnet restore server/Hogsmeade.Server/Hogsmeade.Server.csproj

COPY server/Hogsmeade.Contracts server/Hogsmeade.Contracts
COPY server/Hogsmeade.Server server/Hogsmeade.Server
RUN dotnet publish server/Hogsmeade.Server/Hogsmeade.Server.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "Hogsmeade.Server.dll"]

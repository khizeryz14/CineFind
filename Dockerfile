FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first so the layer is cached until a csproj changes
COPY CineFind.Core/CineFind.Core.csproj CineFind.Core/
COPY CineFind.Api/CineFind.Api.csproj CineFind.Api/
RUN dotnet restore CineFind.Api/CineFind.Api.csproj

COPY CineFind.Core/ CineFind.Core/
COPY CineFind.Api/ CineFind.Api/
RUN dotnet publish CineFind.Api/CineFind.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "CineFind.Api.dll"]
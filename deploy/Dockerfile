FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY Directory.Build.props global.json ./
COPY src/Ncs.Connect.Core/ src/Ncs.Connect.Core/
COPY src/Ncs.Connect.Api/ src/Ncs.Connect.Api/
RUN dotnet restore src/Ncs.Connect.Api/Ncs.Connect.Api.csproj
RUN dotnet publish src/Ncs.Connect.Api/Ncs.Connect.Api.csproj -c Release --no-restore -o /app/publish -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Ncs.Connect.Api.dll"]

FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY src/Support.Api/Support.Api.csproj src/Support.Api/
RUN dotnet restore src/Support.Api/Support.Api.csproj
COPY src/Support.Api/ src/Support.Api/
RUN dotnet publish src/Support.Api/Support.Api.csproj -c Release -o /app/publish
FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app/publish .
EXPOSE 8080
ENTRYPOINT ["dotnet", "Support.Api.dll"]

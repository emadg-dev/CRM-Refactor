# Build and publish the ASP.NET Core API.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY . .
RUN dotnet restore "src/CRM.Api/CRM.Api.csproj"
RUN dotnet publish "src/CRM.Api/CRM.Api.csproj" \
    --configuration Release \
    --no-restore \
    --output /app/publish

# Run using the smaller ASP.NET Core runtime image.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "CRM.Api.dll"]

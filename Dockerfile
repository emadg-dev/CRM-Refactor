# Build and publish the ASP.NET Core API, EF Core migrator and background Worker.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY . .
RUN dotnet restore "src/CRM.Api/CRM.Api.csproj"
RUN dotnet restore "src/CRM.Migrator/CRM.Migrator.csproj"
RUN dotnet restore "src/CRM.Worker/CRM.Worker.csproj"

RUN dotnet publish "src/CRM.Api/CRM.Api.csproj" --configuration Release --no-restore --output /app/publish/api
RUN dotnet publish "src/CRM.Migrator/CRM.Migrator.csproj" --configuration Release --no-restore --output /app/publish/migrator
RUN dotnet publish "src/CRM.Worker/CRM.Worker.csproj" --configuration Release --no-restore --output /app/publish/worker

# Run using the smaller ASP.NET Core runtime image.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

COPY --from=build /app/publish/api ./api
COPY --from=build /app/publish/migrator ./migrator
COPY --from=build /app/publish/worker ./worker

WORKDIR /app/api
ENTRYPOINT ["dotnet", "CRM.Api.dll"]

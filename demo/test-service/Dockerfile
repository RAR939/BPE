FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY Directory.Build.props ./
COPY demo/test-service/ ./demo/test-service/
RUN dotnet publish demo/test-service/Demo.TestService.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
RUN apt-get update && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /data && chown app:app /data
COPY --from=build /app ./
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "Demo.TestService.dll"]

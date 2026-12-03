# Build stage
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

COPY RapLeadAgent.csproj ./
RUN dotnet restore RapLeadAgent.csproj

COPY . ./
RUN dotnet publish RapLeadAgent.csproj -c Release -o /app/publish --no-restore

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish ./

ENV ASPNETCORE_ENVIRONMENT=Production
ENV DOTNET_RUNNING_IN_CONTAINER=true
ENV PORT=8080
ENV RAP_DATA_DIR=/data

RUN mkdir -p /data/data /data/exports
VOLUME ["/data"]

EXPOSE 8080
ENTRYPOINT ["dotnet", "RapLeadAgent.dll"]

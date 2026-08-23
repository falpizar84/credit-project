# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS base
USER $APP_UID
WORKDIR /app
EXPOSE 8080
EXPOSE 8081

FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["Src/Crm/Crm.WebApi/Crm.WebApi.csproj", "Src/Crm/Crm.WebApi/"]
COPY ["Src/Crm/Crm.Application/Crm.Application.csproj", "Src/Crm/Crm.Application/"]
COPY ["Src/Crm/Crm.Domain/Crm.Domain.csproj", "Src/Crm/Crm.Domain/"]
COPY ["Src/Crm/Crm.Infrastructure/Crm.Infrastructure.csproj", "Src/Crm/Crm.Infrastructure/"]
RUN --mount=type=secret,id=nuget_config,target=/root/.nuget/NuGet/NuGet.Config \
    dotnet restore "Src/Crm/Crm.WebApi/Crm.WebApi.csproj"
COPY . .
WORKDIR "/src/Src/Crm/Crm.WebApi"
RUN dotnet build "Crm.WebApi.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN --mount=type=secret,id=nuget_config,target=/root/.nuget/NuGet/NuGet.Config \
    dotnet publish "Crm.WebApi.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "Crm.WebApi.dll"]

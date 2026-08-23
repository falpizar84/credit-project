FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
WORKDIR /app
EXPOSE 5000

ENV ASPNETCORE_URLS=http://+:5000

USER app
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG configuration=Release
WORKDIR /src
COPY ["Src/Gateway/CreditApiGateway/CreditApiGateway.csproj", "Src/Gateway/CreditApiGateway/"]
RUN dotnet restore "Src/Gateway/CreditApiGateway/CreditApiGateway.csproj"
COPY . .
WORKDIR "/src/Src/Gateway/CreditApiGateway"
RUN dotnet build "CreditApiGateway.csproj" -c $configuration -o /app/build

FROM build AS publish
ARG configuration=Release
RUN dotnet publish "CreditApiGateway.csproj" -c $configuration -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "CreditApiGateway.dll"]

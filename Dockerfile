# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/OpenBankingTr.Protocol/*.csproj src/OpenBankingTr.Protocol/
COPY src/OpenBankingTr.Bank/*.csproj src/OpenBankingTr.Bank/
COPY src/OpenBankingTr.Tpp/*.csproj src/OpenBankingTr.Tpp/
RUN dotnet restore src/OpenBankingTr.Bank && dotnet restore src/OpenBankingTr.Tpp
COPY src/ src/
RUN dotnet publish src/OpenBankingTr.Bank --no-restore -c Release -o /out/bank \
 && dotnet publish src/OpenBankingTr.Tpp --no-restore -c Release -o /out/tpp

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
# Oturum ve form koruma anahtarları için yazılabilir tek klasör / the only writable folder
RUN mkdir /data && chown "$APP_UID" /data
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID

FROM runtime AS bank
COPY --from=build /out/bank .
ENTRYPOINT ["dotnet", "OpenBankingTr.Bank.dll"]

FROM runtime AS tpp
COPY --from=build /out/tpp .
ENTRYPOINT ["dotnet", "OpenBankingTr.Tpp.dll"]

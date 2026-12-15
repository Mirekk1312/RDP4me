# Zostavenie: docker build -f relay/Dockerfile -t rdp4me-relay .   (z koreňa projektu)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /s
COPY src/RelayServer.cs src/Wire.cs src/
COPY relay/RDP4me.Relay.csproj relay/RelayMain.cs relay/
RUN dotnet publish relay/RDP4me.Relay.csproj -c Release -r linux-x64 --self-contained \
      -p:PublishSingleFile=true -p:PublishTrimmed=true -p:DebugType=none -o /out

# Minimálny obraz bez shellu, beží ako neprivilegovaný používateľ "app"
FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-noble-chiseled
COPY --from=build /out/rdp4me-relay /app/rdp4me-relay
EXPOSE 21950
# Zoznam technikov: /config/technici.txt (ak chýba, server je otvorený pre všetkých)
ENTRYPOINT ["/app/rdp4me-relay"]
CMD ["21950", "/config/technici.txt"]

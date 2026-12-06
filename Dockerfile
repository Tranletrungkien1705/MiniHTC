FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY *.csproj ./
RUN dotnet restore
COPY . .
RUN dotnet publish -c Release -o /app/publish -p:UseAppHost=false
FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app/publish ./
# Tối ưu cho Render Free (512 MB RAM, inotify limit thấp): Workstation GC + giới hạn heap 352 MB
ENV DOTNET_GCServer=0 \
    DOTNET_GCHeapHardLimit=0x16000000 \
    DOTNET_hostBuilder__reloadConfigOnChange=false
EXPOSE 8080
ENTRYPOINT ["dotnet", "MiniHTC.dll"]

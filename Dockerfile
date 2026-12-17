# MiniHTC â€” build-from-source tá»‘i Æ°u cho Render Free (DOTNET_PROCESSOR_COUNT=1 chá»‘ng Roslyn OOM 64-core)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
ENV DOTNET_PROCESSOR_COUNT=1 \
    DOTNET_GCServer=0 \
    DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER=1 \
    DOTNET_NOLOGO=1
COPY *.csproj ./
COPY Platform/VinaCore.Core/VinaCore.Core.csproj Platform/VinaCore.Core/
RUN dotnet restore
COPY . .
RUN dotnet publish -c Release -o /app/publish -p:UseAppHost=false -p:UseSharedCompilation=false -p:BuildInParallel=false -p:DebugType=none -p:DebugSymbols=false -p:Optimize=false -p:RunAnalyzers=false -p:RunAnalyzersDuringBuild=false -p:ProduceReferenceAssembly=false -m:1 /nr:false

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
RUN apt-get update && apt-get install -y --no-install-recommends libfontconfig1 fonts-dejavu-core && rm -rf /var/lib/apt/lists/*
COPY --from=build /app/publish ./
# Tối ưu cho Render Free (512 MB RAM, inotify limit thấp): Workstation GC + giới hạn heap 336 MB + conserve memory mức 9 + tắt Swagger reflection khi chạy container Production
ENV DOTNET_PROCESSOR_COUNT=1 \
    DOTNET_GCServer=0 \
    DOTNET_GCHeapHardLimit=0x15000000 \
    DOTNET_GCConserveMemory=9 \
    DOTNET_TieredPGO=0 \
    DOTNET_hostBuilder__reloadConfigOnChange=false \
    ENABLE_SWAGGER=false
EXPOSE 8080
ENTRYPOINT ["dotnet", "MiniHTC.dll"]

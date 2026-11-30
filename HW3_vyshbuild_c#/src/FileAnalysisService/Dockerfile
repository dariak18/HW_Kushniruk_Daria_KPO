FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY Directory.Build.props ./
COPY src/Shared/ src/Shared/
COPY src/FileAnalysisService/ src/FileAnalysisService/
RUN dotnet publish src/FileAnalysisService/FileAnalysisService.csproj -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
RUN mkdir /data && chown app:app /data
USER app
ENV ASPNETCORE_HTTP_PORTS=8080
ENV DataPath=/data
EXPOSE 8080
ENTRYPOINT ["dotnet", "FileAnalysisService.dll"]

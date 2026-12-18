FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG SERVICE
WORKDIR /src
COPY Directory.Build.props .
COPY src/Common/Common.csproj src/Common/
COPY src/${SERVICE}/${SERVICE}.csproj src/${SERVICE}/
RUN dotnet restore src/${SERVICE}/${SERVICE}.csproj
COPY src/ src/
RUN dotnet publish src/${SERVICE}/${SERVICE}.csproj -c Release --no-restore -o /out /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
RUN mkdir /data && chown app:app /data
COPY --from=build /out .
USER app
ENV ASPNETCORE_HTTP_PORTS=8080 DB_PATH=/data/service.db
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG PROJECT
ARG CSPROJ
WORKDIR /src
COPY data/ data/
COPY host/ host/
COPY ${PROJECT}/ ${PROJECT}/
RUN dotnet publish ${PROJECT}/${CSPROJ} -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:11.0
ARG DLL
WORKDIR /app
COPY --from=build /app .
ENV APP_DLL=${DLL}
ENTRYPOINT ["sh", "-c", "dotnet $APP_DLL"]

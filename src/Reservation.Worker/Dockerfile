FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY src/Library.Shared/Library.Shared.csproj src/Library.Shared/
COPY src/Reservation.Worker/Reservation.Worker.csproj src/Reservation.Worker/
RUN dotnet restore src/Reservation.Worker/Reservation.Worker.csproj

COPY src/Library.Shared/ src/Library.Shared/
COPY src/Reservation.Worker/ src/Reservation.Worker/
RUN dotnet publish src/Reservation.Worker/Reservation.Worker.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS final
WORKDIR /app

COPY --from=build /app/publish .

USER app

ENTRYPOINT ["dotnet", "Reservation.Worker.dll"]

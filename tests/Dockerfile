# The test runner (platform-test-runner in docker-compose.test.yml): the test projects built once, run by
# run-tests.sh against the test stack's PostgreSQL.
FROM mcr.microsoft.com/dotnet/sdk:11.0.100
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 TZ=UTC
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props ./
COPY src/Sounding.Shared/Sounding.Shared.csproj src/Sounding.Shared/
COPY src/Sounding.Agent/Sounding.Agent.csproj src/Sounding.Agent/
COPY src/Sounding.Dashboard/Sounding.Dashboard.csproj src/Sounding.Dashboard/
COPY tests/Sounding.Agent.Tests/Sounding.Agent.Tests.csproj tests/Sounding.Agent.Tests/
COPY tests/Sounding.IntegrationTests/Sounding.IntegrationTests.csproj tests/Sounding.IntegrationTests/
RUN dotnet restore tests/Sounding.Agent.Tests/Sounding.Agent.Tests.csproj \
    && dotnet restore tests/Sounding.IntegrationTests/Sounding.IntegrationTests.csproj
COPY src/Sounding.Shared/ src/Sounding.Shared/
COPY src/Sounding.Agent/ src/Sounding.Agent/
COPY src/Sounding.Dashboard/ src/Sounding.Dashboard/
COPY tests/ tests/
RUN dotnet build tests/Sounding.Agent.Tests/Sounding.Agent.Tests.csproj -c Release --no-restore \
    && dotnet build tests/Sounding.IntegrationTests/Sounding.IntegrationTests.csproj -c Release --no-restore \
    && cp tests/run-tests.sh ./run-tests.sh && chmod +x run-tests.sh

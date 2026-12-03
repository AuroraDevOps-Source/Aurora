set -eu
mkdir -m 700 /opt/aurora-auth/releases/covan-data-entry-probe
tar -xzf /opt/aurora-auth/releases/covan-data-entry-probe.tar.gz -C /opt/aurora-auth/releases/covan-data-entry-probe
docker cp /opt/aurora-auth/releases/covan-data-entry-probe aurora-auth-api:/tmp/covan-data-entry-probe
docker exec aurora-auth-api dotnet /tmp/covan-data-entry-probe/Probe.dll

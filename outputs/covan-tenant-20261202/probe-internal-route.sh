set -eu
docker run --rm --name aurora-covan-connection-probe --network aurora-auth_default \
 --add-host covan.freightopsconnect.com:172.23.0.12 \
 --env-file /opt/aurora-auth/private/api.env --volumes-from aurora-auth-api:ro \
 -v /opt/aurora-auth/releases/covan-data-entry-probe:/probe:ro \
 --entrypoint dotnet aurora-auth-api:20261202-tenant-tabs-1 /probe/Probe.dll

set -eu
mkdir -p /opt/aurora-auth/releases/manifest-times-search-probe-20261202
tar -xzf /opt/aurora-auth/releases/manifest-times-search-probe-20261202.tar.gz -C /opt/aurora-auth/releases/manifest-times-search-probe-20261202
docker run --rm --name aurora-manifest-readonly-probe --network aurora-auth_default \
 --env-file /opt/aurora-auth/private/api.env --volumes-from aurora-auth-api:ro \
 -v /opt/aurora-auth/releases/manifest-times-search-probe-20261202:/probe:ro \
 --entrypoint dotnet aurora-auth-api:20261202-covan-data-entry-1 /probe/ManifestProbe.dll read-only

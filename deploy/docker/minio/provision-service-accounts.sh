#!/usr/bin/env sh
# Fase D0/D-Customer (+ Correspondence Fase 8, + Scribe, + Documents) — crea las cuentas de
# servicio scoped que reemplazan el uso de las credenciales root de MinIO (MINIO_ROOT_USER/
# PASSWORD) en Signature/CommunicationTranscriptWorker/Customer/Correspondence/Scribe/Tenant/
# Documents. Cada una solo puede s3:PutObject bajo su propio prefijo en taxvision-temp/* (ver
# policies/*.json) — nunca leer, listar ni tocar taxvision-storage/taxvision-quarantine.
#
# Notification tuvo una cuenta propia ("notification-worker") para el modulo de sync IMAP
# entrante — se elimino junto con ese modulo en la Fase 17 del plan de hardening/migracion
# (ver README §28.1). Si un futuro modulo de Notification vuelve a necesitar subir binarios
# a MinIO directo, se reprovisiona igual que las demas, no se reusa este historial.
#
# Los access keys y los nombres de variable *_MINIO_SECRET de abajo son EXACTAMENTE
# los que consume deploy/docker/docker-compose.yml (Signature__Minio__AccessKey,
# TRANSCRIPT_WORKER_MINIO_ACCESS_KEY, Customer__Minio__AccessKey,
# Correspondence__Minio__AccessKey, Scribe__Minio__AccessKey, Tenant__Minio__AccessKey,
# Auth__Minio__AccessKey) — si los cambias aca, cambialos tambien alla o los servicios dejan
# de poder autenticarse.
#
# Auth ("auth-worker") se sumo con la Auditoria del gap MinIO/legal-docs: PlatformAdmin sube
# documentos legales (ToS/Privacy Policy) directo a taxvision-temp/auth/*, mismo patron D0/D1.
#
# CommunicationRecorder ("communication-recorder", F7) sube compuesto y pistas de audio a
# taxvision-temp/recording/* (RECORDER_MINIO_ACCESS_KEY en compose). Unica policy con algo mas que
# PutObject: minio-js 8 sube por multipart todo lo que supera la parte minima (compuestos de cientos
# de MB) y antes de iniciar busca uploads incompletos (ListBucketMultipartUploads sobre el bucket,
# MinIO no admite acotarlo por prefijo) y sus partes; AbortMultipartUpload limpia un intento fallido.
# Sigue sin poder leer ni borrar objetos.
#
# Se ejecuta automaticamente como parte del deploy (ver el servicio "minio-provision"
# en docker-compose.yml, profile "tools", y el workflow deploy.yml) DESPUES de que
# minio este healthy. Tambien se puede correr a mano contra cualquier entorno.
# Requiere el cliente `mc` (https://min.io/docs/minio/linux/reference/minio-mc.html).
#
# Uso manual:
#   MINIO_ALIAS=local MINIO_ENDPOINT=http://localhost:9000 \
#   MINIO_ROOT_USER=... MINIO_ROOT_PASSWORD=... \
#   SIGNATURE_MINIO_SECRET=... TRANSCRIPT_WORKER_MINIO_SECRET=... \
#   CUSTOMER_MINIO_SECRET=... CORRESPONDENCE_MINIO_SECRET=... SCRIBE_MINIO_SECRET=... \
#   TENANT_MINIO_SECRET=... AUTH_MINIO_SECRET=... RECORDER_MINIO_SECRET=... \
#   ./provision-service-accounts.sh
#
# Los *_MINIO_SECRET son las contrasenas que despues van en cada servicio como
# Minio__AccessKey/Minio__SecretKey (appsettings/user-secrets), NUNCA en este repo.

set -eu

MINIO_ALIAS="${MINIO_ALIAS:?Set MINIO_ALIAS (ej. local, prod)}"
MINIO_ENDPOINT="${MINIO_ENDPOINT:?Set MINIO_ENDPOINT (ej. http://localhost:9000)}"
MINIO_ROOT_USER="${MINIO_ROOT_USER:?Set MINIO_ROOT_USER}"
MINIO_ROOT_PASSWORD="${MINIO_ROOT_PASSWORD:?Set MINIO_ROOT_PASSWORD}"

mc alias set "$MINIO_ALIAS" "$MINIO_ENDPOINT" "$MINIO_ROOT_USER" "$MINIO_ROOT_PASSWORD"

provision() {
  service_name="$1"
  access_key="$2"
  secret_key="$3"
  policy_file="$4"

  mc admin policy create "$MINIO_ALIAS" "${service_name}-source" "$policy_file"
  # idempotente: si el user ya existe, mc admin user add actualiza la password.
  mc admin user add "$MINIO_ALIAS" "$access_key" "$secret_key"
  mc admin policy attach "$MINIO_ALIAS" "${service_name}-source" --user "$access_key"
}

provision "signature" "signature-worker" "${SIGNATURE_MINIO_SECRET:?Set SIGNATURE_MINIO_SECRET}" \
  "$(dirname "$0")/policies/signature-source.json"
provision "transcript" "communication-transcript-worker" "${TRANSCRIPT_WORKER_MINIO_SECRET:?Set TRANSCRIPT_WORKER_MINIO_SECRET}" \
  "$(dirname "$0")/policies/transcript-source.json"
provision "customer" "customer-worker" "${CUSTOMER_MINIO_SECRET:?Set CUSTOMER_MINIO_SECRET}" \
  "$(dirname "$0")/policies/customer-source.json"
provision "correspondence" "correspondence-worker" "${CORRESPONDENCE_MINIO_SECRET:?Set CORRESPONDENCE_MINIO_SECRET}" \
  "$(dirname "$0")/policies/correspondence-source.json"
provision "scribe" "scribe-worker" "${SCRIBE_MINIO_SECRET:?Set SCRIBE_MINIO_SECRET}" \
  "$(dirname "$0")/policies/scribe-source.json"
provision "tenant" "tenant-worker" "${TENANT_MINIO_SECRET:?Set TENANT_MINIO_SECRET}" \
  "$(dirname "$0")/policies/tenant-source.json"
provision "documents" "documents-worker" "${DOCUMENTS_MINIO_SECRET:?Set DOCUMENTS_MINIO_SECRET}" \
  "$(dirname "$0")/policies/documents-source.json"
provision "auth" "auth-worker" "${AUTH_MINIO_SECRET:?Set AUTH_MINIO_SECRET}" \
  "$(dirname "$0")/policies/auth-source.json"
provision "recording" "communication-recorder" "${RECORDER_MINIO_SECRET:?Set RECORDER_MINIO_SECRET}" \
  "$(dirname "$0")/policies/recording-source.json"
# D-49 (SP-14): CloudStorage deja la credencial raíz; solo sus cuatro buckets.
provision "cloudstorage" "cloudstorage-worker" "${CLOUDSTORAGE_MINIO_SECRET:?Set CLOUDSTORAGE_MINIO_SECRET}" \
  "$(dirname "$0")/policies/cloudstorage-source.json"

echo "Done. Set Minio__AccessKey/Minio__SecretKey in each service to the access-key/secret used above."

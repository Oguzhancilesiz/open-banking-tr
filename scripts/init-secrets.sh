#!/bin/sh
# Demo anahtarlarını üretir. İki taraf yalnız kendi özel anahtarını ve karşı tarafın açık anahtarını alır.
# Generates demo keys. Each side only gets its own private key and the other side's public key.
#
# Kullanım / usage: scripts/init-secrets.sh [.secrets/bank] [.secrets/tpp]
set -eu
umask 077

bank="${1:-.secrets/bank}"
tpp="${2:-.secrets/tpp}"
code=9901

if [ -f "$bank/.ready" ] && [ -f "$tpp/.ready" ]; then
    echo "Secrets already exist, nothing to do."
    exit 0
fi

mkdir -p "$bank" "$tpp"

new_key() { openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out "$1" 2>/dev/null; }

new_key "$bank/bank-private.pem"
new_key "$bank/gateway-private.pem"
new_key "$tpp/tpp-private.pem"
openssl pkey -in "$bank/bank-private.pem" -pubout -out "$tpp/bank-public.pem"
openssl pkey -in "$tpp/tpp-private.pem" -pubout -out "$bank/tpp-$code-public.pem"

openssl rand -hex 32 | tr -d '\n' > "$tpp/client-secret.txt"
openssl dgst -sha256 -r "$tpp/client-secret.txt" | cut -d' ' -f1 > "$bank/tpp-$code-client-secret.sha256"

touch "$bank/.ready" "$tpp/.ready"

# Konteynerler root olmayan bir kullanıcıyla çalışır. / Containers run as a non-root user.
if [ -n "${OWNER:-}" ]; then
    chown -R "$OWNER" "$bank" "$tpp"
fi
echo "Secrets created in $bank and $tpp."

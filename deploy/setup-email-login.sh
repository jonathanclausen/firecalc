#!/usr/bin/env bash
# One-time setup for sign-in codes by email (backend/src/FireCalc.Api/Auth/EmailLogin.cs).
# Run it in Cloud Shell, signed in as the project owner:
#
#   bash deploy/setup-email-login.sh <project-id>
#
# It lets the API services manage Firebase users and sign Firebase custom tokens as themselves (no
# key files), and stores the SMTP password in Secret Manager. Safe to run again.
set -euo pipefail

PROJECT_ID=${1:?usage: setup-email-login.sh <project-id>}
gcloud config set project "$PROJECT_ID" >/dev/null
sa() { echo "firecalc-$1@$PROJECT_ID.iam.gserviceaccount.com"; }

gcloud services enable identitytoolkit.googleapis.com iamcredentials.googleapis.com

for api in api api-preview; do
  # Find or create the Firebase user for an email that just proved itself with a code.
  gcloud projects add-iam-policy-binding "$PROJECT_ID" \
    --member="serviceAccount:$(sa "$api")" --role=roles/firebaseauth.admin --condition=None >/dev/null
  # Sign the custom token with its own identity (IAM signJwt).
  gcloud iam service-accounts add-iam-policy-binding "$(sa "$api")" \
    --member="serviceAccount:$(sa "$api")" --role=roles/iam.serviceAccountTokenCreator >/dev/null
done

if ! gcloud secrets describe firecalc-smtp >/dev/null 2>&1; then
  read -rsp "Password of the mail account the codes are sent from, then Enter: " password
  echo
  printf %s "$password" | gcloud secrets create firecalc-smtp --replication-policy=automatic --data-file=-
  unset password
else
  echo "firecalc-smtp already exists; to change it: gcloud secrets versions add firecalc-smtp --data-file=-"
fi
for api in api api-preview; do
  gcloud secrets add-iam-policy-binding firecalc-smtp \
    --member="serviceAccount:$(sa "$api")" --role=roles/secretmanager.secretAccessor >/dev/null
done

echo "Done. Now set the GitHub repository variables SMTP_HOST, SMTP_USER and SMTP_FROM and deploy again."

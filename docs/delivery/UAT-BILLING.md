# Billing on UAT: set-up and test script

How to turn on payments in UAT with Stripe **test** keys (D577) and check them as a member and as staff. No real money moves. Production refuses to start with billing on, and a live key is refused everywhere.

Everything here is done by the owner. Never paste a key into a chat, an issue or a commit.

## 1. Stripe (test side)

1. In the Stripe Dashboard, switch to the test side: <https://dashboard.stripe.com/test/apikeys>.
2. **Restricted key** for UAT (`rk_test_…`). The quickest way is to duplicate the restricted key that already works locally. To make a new one, give it:
   - **Write:** Customers, Products, Prices, Checkout Sessions, Subscriptions, Customer portal, Charges and Refunds.
   - **Read:** Invoices, PaymentIntents, Disputes.
3. Copy the **publishable key** (`pk_test_…`) from the same page.
4. **Webhook:** <https://dashboard.stripe.com/test/webhooks> → add an endpoint.
   - Address: `https://api-uat.swoovr.app/api/webhooks/stripe`
   - Events: `checkout.session.completed`, `checkout.session.async_payment_succeeded`, `customer.subscription.created`, `customer.subscription.updated`, `customer.subscription.deleted`, `invoice.paid`, `invoice.payment_failed`, `charge.refunded`, `refund.updated`, `charge.dispute.created`, `charge.dispute.funds_withdrawn`, `charge.dispute.funds_reinstated`, `charge.dispute.closed`
   - Copy its **signing secret** (`whsec_…`). This is not the secret that `stripe listen` prints.

## 2. GitHub (`uat` environment)

The two secrets are asked for, so they don't reach your shell history:

```bash
gh secret set UAT_STRIPE_SECRET_KEY --env uat
gh secret set UAT_STRIPE_WEBHOOK_SECRET --env uat
gh variable set UAT_STRIPE_PUBLISHABLE_KEY --env uat --body 'pk_test_...'
gh variable set UAT_BILLING_ENABLED --env uat --body true
```

`gh variable list --env uat` and `gh secret list --env uat` show the names. To turn billing off again, set `UAT_BILLING_ENABLED` to `false` and deploy.

## 3. Entra (who sees amounts)

1. App registration **Swoovr UAT staff** → **App roles** → create `Billing` (the Value exactly so; allowed member types Users/Groups; enabled).
2. Create the security group **Swoovr UAT Billing** and add people to it directly. They must be in **Swoovr UAT** too.
3. Enterprise app → **Users and groups** → assign the group with the **Billing** role.

It applies at the person's next Microsoft sign-in and gives reading only. The root admin can also tick **Billing** by hand: **Staff accounts** → the person. Refunds, disputes and the rest are ticked there, under **Billing permissions** (D578).

## 4. Release

1. Merge the release PR from `dev` into `main`.
2. Run `./scripts/update-release.sh X.Y.Z`. It tags, deploys and watches the deployment. `DEPLOYMENT_MODE` stays `upgrade`, which keeps the existing test accounts.
3. A missing, wrong or live Stripe value stops the deployment before anything changes and names the setting.
4. Once, on the server, make the test products and prices. It changes nothing that already exists:

   ```bash
   cd /opt/swoovr/swoovr-uat && ./bin/swoovr job api-command billing catalogue
   ```

   It should print four lines: Plus at AUD 7.99 and 79.99, Premium at AUD 14.99 and 149.99.
5. Check that Stripe can reach UAT. An unsigned call must answer `400`; `404` means billing is still off:

   ```bash
   curl -s -o /dev/null -w '%{http_code}\n' -X POST https://api-uat.swoovr.app/api/webhooks/stripe -d '{}'
   ```

## 5. Test script

Use an existing test member on <https://uat.swoovr.app>. A member with a complimentary plan (a founder, for example) can't buy the plan they already have for free: a founder with Plus can buy only Premium.

| # | Do this | Expect |
| --- | --- | --- |
| 1 | **Membership & billing → See plans**, choose Plus monthly, pay with `4000 0000 0000 0002` | The card is declined and the plan stays Free |
| 2 | Pay with `4242 4242 4242 4242`, any future date, any CVC | Plus at once; "Renews on …"; billed by Stripe |
| 3 | Open **See plans** again | Buying a second plan isn't offered |
| 4 | **Manage** → cancel on Stripe's page → go back | "Cancelled. You keep your plan until …"; Plus still works |
| 5 | **Account settings → Your data and account** | The plan, the date it is paid until, and that the time left is lost |
| 6 | Admin as **Support**: **Accounts** → the member → **Membership** | Plan, billed by, state, paid until. No amounts |
| 7 | Admin as **Billing**: **Member billing** → find by email | The same, plus price, payments and Stripe references. No other member page opens |
| 8 | In the Stripe Dashboard, refund the payment in full | Within a minute the refund shows in **Member billing**. The plan stays: a refund alone does not end it yet (#798) |
| 9 | With a second member, buy a plan, then ask to delete the account | Renewal turns off in Stripe within a minute. **Cancel deletion** brings the plan back, with renewal still off |

If a payment doesn't show, look at the webhook endpoint in Stripe: each event should say **200**. **400** usually means the signing secret is from another endpoint. Swoovr also reads Stripe itself, so a missed event is picked up within a day.

## Not there yet

- Sending a refund, answering a dispute or changing a plan from Admin (#798, #803). Use the Stripe Dashboard.
- Paying through Apple or Google (#810, #811). The member and staff pages already say so when a store bills a member (D574), but nothing creates those records yet.

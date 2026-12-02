# AWS Cloud Lab: 3-Tier Web Application on AWS

A hands-on project where I designed, deployed, secured, and troubleshot a 3-tier web application on AWS: a custom VPC, a layered ASP.NET Core API on EC2 behind Nginx, and a private, encrypted PostgreSQL database on Amazon RDS that the API reads and writes over SSL, with credentials fetched from **AWS Secrets Manager** through an **EC2 IAM role** (no passwords or access keys on the server).

I built this after earning the **AWS Certified Solutions Architect – Associate** certification, to turn the theory into real, working infrastructure.

---

## Architecture

```mermaid
flowchart TB
    User([User / Browser]) -->|HTTP :80| IGW[Internet Gateway]

    subgraph VPC["VPC cloud-lab-vpc (10.0.0.0/16) · ap-southeast-2"]
        IGW --> PubRT{{public-rt<br/>0.0.0.0/0 → IGW}}

        subgraph AZa["Availability Zone A"]
            PubA["public-a 10.0.1.0/24"]
            PrivA["private-a 10.0.11.0/24"]
        end
        subgraph AZb["Availability Zone B"]
            PubB["public-b 10.0.2.0/24"]
            PrivB["private-b 10.0.12.0/24"]
        end

        PubRT --- PubA
        PubRT --- PubB

        subgraph WebSG["Security group: web-sg (HTTP from anywhere, SSH from my IP only)"]
            EC2["EC2 web-1 · Amazon Linux 2023<br/>Nginx :80 → .NET API :5000 (systemd)"]
        end
        PubA --- EC2

        subgraph DBSG["Security group: db-sg (5432 from web-sg only)"]
            RDS[("Amazon RDS PostgreSQL<br/>private, encrypted (KMS)")]
        end
        PrivA --- RDS
        PrivB --- RDS

        EC2 -->|TCP 5432, inside VPC| RDS
    end

    SM[("AWS Secrets Manager<br/>cloudlab/db (KMS-encrypted)")]
    EC2 -.->|GetSecretValue via IAM role<br/>cloudlab-ec2-role| SM
```

**Request flow:** Browser → Internet Gateway → public route table → `web-sg` (port 80) → EC2 → Nginx (reverse proxy) → ASP.NET Core API on `localhost:5000` (controller → service → repository) → RDS PostgreSQL over the private network, encrypted with SSL. At startup, the API reads the DB credentials from Secrets Manager using the instance's IAM role.

---

## What I built

### 1. Networking (Amazon VPC)
- Custom VPC `10.0.0.0/16`, built manually (not with the wizard) to understand each component.
- **4 subnets across 2 Availability Zones:** two public (`10.0.1.0/24`, `10.0.2.0/24`) and two private (`10.0.11.0/24`, `10.0.12.0/24`).
- **Internet Gateway** attached to the VPC.
- **Separate route tables:** `public-rt` (`0.0.0.0/0 → IGW`) for public subnets, and `private-rt` (local route only) for private subnets. The VPC's main route table is left private, so new subnets are private by default.
- Auto-assign public IPv4 enabled only on the public subnets.

### 2. Compute (Amazon EC2)
- `t3.micro` instance running **Amazon Linux 2023** in a public subnet.
- **Nginx** installed as a reverse proxy, forwarding `/api/*` and `/health` to the .NET app.
- **IAM role `cloudlab-ec2-role`** attached through an instance profile, giving the app temporary, auto-rotating AWS credentials (no access keys).
- **ASP.NET Core Web API** published as a self-contained `linux-x64` build, copied with `scp`, and run as a **systemd service** (starts on boot, restarts automatically on failure, runs as a non-root user).

### 3. Database (Amazon RDS)
- **PostgreSQL** on `db.t4g.micro` (AWS Graviton / ARM).
- Placed in a **DB subnet group** of the two private subnets only. **Public access disabled.**
- **Encryption at rest** with AWS KMS (`aws/rds`).
- Verified connectivity from the EC2 instance with `psql` (create table, insert, select).
- Connected the API to RDS using **Npgsql** with **connection pooling** (`NpgsqlDataSource`) and **SSL required** for data in transit.

### 4. Application architecture (ASP.NET Core)
The API follows a **layered architecture** with dependency injection:

```
Controllers/   → HTTP layer: HealthController, InfoController, VisitsController
Services/      → Business logic: IVisitService / VisitService
Repositories/  → Data access (PostgreSQL via Npgsql): IVisitRepository / VisitRepository
Models/        → Response models: VisitSummary
Configuration/ → ConnectionStringResolver: builds the connection string from Secrets Manager (AWS SDK)
Program.cs     → Configuration and dependency injection only
```

- Each layer depends on an **interface**, so layers are decoupled and testable.
- `NpgsqlDataSource` is registered as a **singleton** for connection pooling; services and repositories are **scoped** per request.
- **Parameterized SQL** prevents SQL injection.
- The app **fails fast** at startup if the connection string is missing, and returns **HTTP 503** (with the real error logged, not exposed) if the database is unreachable.

### 5. Security
| Layer | Control |
|---|---|
| Account | MFA on sign-in, AWS Budgets alert for cost control |
| Identity | Dedicated IAM user for CLI/Terraform, no console access, no long-lived keys created until needed |
| Network | Database in private subnets with no route to the internet and no public IP |
| Firewall: web tier | `web-sg`: HTTP 80 from anywhere, **SSH 22 from my IP only** (`/32`) |
| Firewall: data tier | `db-sg`: PostgreSQL 5432 allowed **only from `web-sg`** (security-group referencing, not IP addresses) |
| Server | App runs as a non-root user on an internal port; only Nginx is exposed |
| Secrets | DB credentials stored in **AWS Secrets Manager** (`cloudlab/db`, KMS-encrypted). The app fetches them at startup; **no password on the server**, in `appsettings.json`, or in Git |
| Server identity | **IAM role** `cloudlab-ec2-role` with a least-privilege inline policy: only `secretsmanager:GetSecretValue` on `cloudlab/db`. Temporary credentials via the Instance Metadata Service, so no access keys are stored |
| Data in transit | `SSL Mode=Require` between the API and RDS |

### 6. Cost management
- Free-tier-sized resources, an AWS Budgets alert, and EC2/RDS **stopped when not in use**.
- No NAT Gateway or Elastic IP kept running, since both are billed hourly.

---

## API endpoints

| Endpoint | Description |
|---|---|
| `GET /` | Basic "running" message |
| `GET /health` | Health check: `{"status":"healthy"}`, ready for a load balancer health check |
| `GET /api/info` | Returns the server hostname, UTC time, and environment, useful for seeing which server handled a request behind a load balancer |
| `GET /api/visits` | Records a visit in **RDS PostgreSQL** and returns the total count: `{"totalVisits":2,"server":"ip-10-0-1-65","time":"..."}`. Proves the full browser → Nginx → API → RDS path |

---

## Deployment steps (summary)

```bash
# On my laptop: build for Linux (output kept OUTSIDE the project folder)
dotnet publish -c Release -r linux-x64 --self-contained true -o ../CloudLabApi-publish
tar -czf cloudlabapi.tar.gz -C ../CloudLabApi-publish .

# Copy one archive to EC2 (note the ":~/" — without it scp creates a local file)
scp -i cloud-lab-key.pem cloudlabapi.tar.gz ec2-user@<EC2_PUBLIC_IP>:~/

# On EC2: one-time setup
sudo dnf install -y nginx libicu
sudo systemctl enable --now nginx

# On EC2: deploy a new version
sudo systemctl stop cloudlabapi
rm -rf ~/cloudlabapi && mkdir ~/cloudlabapi
tar -xzf ~/cloudlabapi.tar.gz -C ~/cloudlabapi
chmod +x ~/cloudlabapi/CloudLabApi
sudo systemctl start cloudlabapi

# Credentials come from Secrets Manager (no password on the server).
# The service only needs the secret's NAME and the region:
#   Environment=Database__SecretId=cloudlab/db
#   Environment=AWS_REGION=ap-southeast-2
aws sts get-caller-identity          # → assumed-role/cloudlab-ec2-role/...
```

<details>
<summary>systemd unit: <code>/etc/systemd/system/cloudlabapi.service</code></summary>

```ini
[Unit]
Description=CloudLabApi .NET Web API
After=network.target

[Service]
WorkingDirectory=/home/ec2-user/cloudlabapi
ExecStart=/home/ec2-user/cloudlabapi/CloudLabApi
Restart=always
RestartSec=5
User=ec2-user
Environment=ASPNETCORE_URLS=http://localhost:5000
Environment=ASPNETCORE_ENVIRONMENT=Production
Environment=Database__SecretId=cloudlab/db
Environment=AWS_REGION=ap-southeast-2

[Install]
WantedBy=multi-user.target
```
</details>

<details>
<summary>IAM policy on <code>cloudlab-ec2-role</code> (least privilege)</summary>

```json
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Sid": "ReadCloudLabDbSecret",
      "Effect": "Allow",
      "Action": "secretsmanager:GetSecretValue",
      "Resource": "arn:aws:secretsmanager:ap-southeast-2:<account-id>:secret:cloudlab/db-*"
    }
  ]
}
```
Verified from the instance: reading `cloudlab/db` works, while `list-secrets` and `s3 ls` return **AccessDenied**.
</details>

<details>
<summary>Nginx reverse proxy: <code>/etc/nginx/default.d/cloudlabapi.conf</code></summary>

```nginx
location /api/ {
    proxy_pass http://127.0.0.1:5000;
    proxy_set_header Host $host;
    proxy_set_header X-Real-IP $remote_addr;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
}

location = /health {
    proxy_pass http://127.0.0.1:5000;
}
```
</details>

---

## Issues I troubleshot

| Problem | Root cause | Fix |
|---|---|---|
| `UNPROTECTED PRIVATE KEY FILE` / `Permission denied (publickey)` | The `.pem` key on Windows was readable by other users, so SSH ignored it | Moved the key to the user profile and restricted permissions with `icacls` |
| SSH `Connection timed out` | The instance was stopped, and its public IP changes on every stop/start | Started the instance and used the new IP (no Elastic IP, to avoid idle charges) |
| `chmod: cannot access 'cloudlabapi'` | Linux is case-sensitive; the binary is `CloudLabApi` | Used the exact file name (and Tab completion) |
| App crashed on start: `Aborted (core dumped)` | Self-contained .NET still needs the ICU globalization library, which isn't installed on Amazon Linux 2023 | `sudo dnf install -y libicu` |
| Browser timed out on `https://` | Only HTTP (port 80) is allowed; port 443 is closed and no certificate is configured | Used `http://` (HTTPS planned with ALB + ACM) |
| RDS subnet group creation failed | Both selected subnets were in the same AZ (and one was public) | Selected `private-a` and `private-b` across two AZs |
| `dotnet build` compiled files inside `publish/` | New source files were accidentally created in the old publish output folder, which sits inside the project, and .NET compiles every `.cs` under the project | Moved them to the project root and now publish to a folder **outside** the project |
| New version never reached the server | `scp` was run without `:~/` after the host, so it created a local file named `ec2-user@<ip>` | Re-ran `scp` with `:~/` and checked `git status` before committing so the stray file wasn't pushed |
| Connection string pasted at the shell prompt instead of inside the editor | The `;` characters split it into separate shell commands, leaving the password in shell history | Cleared the shell variables and `~/.bash_history`. The database stays protected by private subnets, no public access, and `db-sg` (web tier only); the credential has since been moved to AWS Secrets Manager and the file deleted |

---

## Next steps

- [x] Connect the API to RDS (`/api/visits`) with a layered architecture and the connection string kept out of code
- [x] Move the database credential to **AWS Secrets Manager**, read via an **IAM role** on EC2 (no password on the server)
- [ ] Enable **secret rotation** in Secrets Manager
- [ ] Use a dedicated least-privilege database user instead of the master user
- [ ] Upgrade from .NET 9 to **.NET 10 (LTS)**
- [ ] **Application Load Balancer** + **Auto Scaling group** across both AZs
- [ ] **HTTPS** with AWS Certificate Manager
- [ ] **CloudWatch** alarms and log collection, **CloudTrail** auditing
- [ ] Rebuild all infrastructure as code with **Terraform**
- [ ] **AWS Lambda (Python)** to stop EC2/RDS outside working hours (cost optimization)
- [ ] **Systems Manager Session Manager** to replace SSH

---

## Tech stack

**AWS:** VPC, EC2, RDS (PostgreSQL), IAM (users, roles, instance profiles), Secrets Manager, KMS, Security Groups, AWS Budgets
**Server:** Amazon Linux 2023, Nginx, systemd
**Application:** C#, ASP.NET Core Web API (controllers, services, repositories, DI), Npgsql, AWS SDK for .NET, Git

---

**Author:** Abdul Nayeem · [LinkedIn](https://linkedin.com/in/abdul-nayeem-240a452a6)

# AWS Cloud Lab: 3-Tier Web Application on AWS

A hands-on project where I designed, deployed, secured, and troubleshot a 3-tier web application on AWS: a custom VPC, an ASP.NET Core API on EC2 behind Nginx, and a private PostgreSQL database on Amazon RDS.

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
```

**Request flow:** Browser → Internet Gateway → public route table → `web-sg` (port 80) → EC2 → Nginx (reverse proxy) → ASP.NET Core API on `localhost:5000` → RDS PostgreSQL over the private network.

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
- **ASP.NET Core Web API** published as a self-contained `linux-x64` build, copied with `scp`, and run as a **systemd service** (starts on boot, restarts automatically on failure, runs as a non-root user).

### 3. Database (Amazon RDS)
- **PostgreSQL** on `db.t4g.micro` (AWS Graviton / ARM).
- Placed in a **DB subnet group** of the two private subnets only. **Public access disabled.**
- **Encryption at rest** with AWS KMS (`aws/rds`).
- Verified connectivity from the EC2 instance with `psql` (create table, insert, select).

### 4. Security
| Layer | Control |
|---|---|
| Account | MFA on sign-in, AWS Budgets alert for cost control |
| Identity | Dedicated IAM user for CLI/Terraform, no console access, no long-lived keys created until needed |
| Network | Database in private subnets with no route to the internet and no public IP |
| Firewall: web tier | `web-sg`: HTTP 80 from anywhere, **SSH 22 from my IP only** (`/32`) |
| Firewall: data tier | `db-sg`: PostgreSQL 5432 allowed **only from `web-sg`** (security-group referencing, not IP addresses) |
| Server | App runs as a non-root user on an internal port; only Nginx is exposed |
| Secrets | No passwords or keys committed to this repository (`.gitignore` excludes `*.pem`, build output) |

### 5. Cost management
- Free-tier-sized resources, an AWS Budgets alert, and EC2/RDS **stopped when not in use**.
- No NAT Gateway or Elastic IP kept running, since both are billed hourly.

---

## API endpoints

| Endpoint | Description |
|---|---|
| `GET /` | Basic "running" message |
| `GET /health` | Health check: `{"status":"healthy"}`, ready for a load balancer health check |
| `GET /api/info` | Returns the server hostname, UTC time, and environment, useful for seeing which server handled a request behind a load balancer |

---

## Deployment steps (summary)

```bash
# On my laptop: build for Linux
dotnet publish -c Release -r linux-x64 --self-contained true -o publish

# Copy to EC2
scp -i cloud-lab-key.pem -r publish ec2-user@<EC2_PUBLIC_IP>:~/cloudlabapi

# On EC2: dependencies and web server
sudo dnf install -y nginx libicu
sudo systemctl enable --now nginx

# Run the API as a service (unit file below), then reload Nginx
sudo systemctl daemon-reload
sudo systemctl enable --now cloudlabapi
sudo nginx -t && sudo systemctl reload nginx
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

[Install]
WantedBy=multi-user.target
```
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

---

## Next steps

- [ ] Connect the API to RDS (`/api/visits` endpoint) with the password supplied via environment, then **AWS Secrets Manager** and an **IAM role** for EC2
- [ ] **Application Load Balancer** + **Auto Scaling group** across both AZs
- [ ] **HTTPS** with AWS Certificate Manager
- [ ] **CloudWatch** alarms and log collection, **CloudTrail** auditing
- [ ] Rebuild all infrastructure as code with **Terraform**
- [ ] **AWS Lambda (Python)** to stop EC2/RDS outside working hours (cost optimization)
- [ ] **Systems Manager Session Manager** to replace SSH

---

## Tech stack

**AWS:** VPC, EC2, RDS (PostgreSQL), IAM, KMS, Security Groups, AWS Budgets
**Server:** Amazon Linux 2023, Nginx, systemd
**Application:** C#, ASP.NET Core (.NET), Git

---

**Author:** Abdul Nayeem · [LinkedIn](https://linkedin.com/in/abdul-nayeem-240a452a6)

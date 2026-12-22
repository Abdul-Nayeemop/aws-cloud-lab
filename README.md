# AWS Cloud Lab: Highly Available 3-Tier Web Application on AWS

A hands-on project where I designed, deployed, secured, monitored and troubleshot a highly available 3-tier web application on AWS: a custom VPC, an **Application Load Balancer** in front of an **EC2 Auto Scaling group** running a layered ASP.NET Core API behind Nginx, and a private, encrypted PostgreSQL database on Amazon RDS. Database credentials come from **AWS Secrets Manager** through an **EC2 IAM role** (no passwords or access keys on any server), and the whole stack is monitored with **CloudWatch** metrics, alarms, email alerts and centralized logs.

I built this after earning the **AWS Certified Solutions Architect – Associate** certification, to turn the theory into real, working infrastructure.

### Project journey

| Stage | What I did | Where |
|---|---|---|
| 1. Console | Built the 3-tier app by hand in the AWS console (this README) | this repo |
| 2. Infrastructure as Code | Rebuilt the whole stack in **Terraform**: remote state, modules, alarms, import | [cloudlab-terraform](https://github.com/Abdul-Nayeemop/cloudlab-terraform) |
| 3. Containers | Packaged the API with **Docker**, pushed to **Amazon ECR**, ran it on **ECS Fargate** | `Dockerfile` here · [cloudlab-ecs](https://github.com/Abdul-Nayeemop/cloudlab-ecs) |
| 4. CI/CD | **GitHub Actions** builds and pushes every commit to ECR and deploys it to ECS, using **OIDC** (no access keys) | [`.github/workflows`](.github/workflows) · [cloudlab-cicd](https://github.com/Abdul-Nayeemop/cloudlab-cicd) |

---

## Architecture

```mermaid
flowchart TB
    User([User / Browser]) -->|HTTP :80| IGW[Internet Gateway]

    subgraph VPC["VPC cloud-lab-vpc (10.0.0.0/16) · ap-southeast-2"]
        IGW --> ALB

        subgraph ALBSG["alb-sg: HTTP 80 from anywhere"]
            ALB["Application Load Balancer<br/>cloudlab-alb · public-a + public-b<br/>health check GET /health"]
        end

        subgraph ASG["Auto Scaling group cloudlab-web-asg (min 2 · max 3) · web-sg: HTTP 80 from alb-sg only"]
            EC2a["EC2 · AZ a · public-a<br/>Nginx :80 → .NET API :5000"]
            EC2b["EC2 · AZ b · public-b<br/>Nginx :80 → .NET API :5000"]
        end

        ALB --> EC2a
        ALB --> EC2b

        subgraph DBSG["db-sg: 5432 from web-sg only · private-a + private-b"]
            RDS[("Amazon RDS PostgreSQL<br/>private, encrypted (KMS)")]
        end

        EC2a -->|TCP 5432, SSL| RDS
        EC2b -->|TCP 5432, SSL| RDS
    end

    SM[("AWS Secrets Manager<br/>cloudlab/db")]
    CW["Amazon CloudWatch<br/>metrics · alarms · Logs"]
    SNS["Amazon SNS<br/>cloudlab-alerts → email"]

    EC2a -.->|GetSecretValue via IAM role| SM
    EC2b -.->|GetSecretValue via IAM role| SM
    EC2a -.->|CloudWatch agent: logs, memory, disk| CW
    EC2b -.->|CloudWatch agent: logs, memory, disk| CW
    ALB -.->|UnHealthyHostCount, requests| CW
    CW -->|alarm| SNS
```

**Request flow:** Browser → Internet Gateway → ALB (`alb-sg`, port 80) → a healthy server in the target group (`web-sg` accepts port 80 **only from `alb-sg`**) → Nginx → ASP.NET Core API on `localhost:5000` (controller → service → repository) → RDS PostgreSQL over the private network, encrypted with SSL (`db-sg` accepts 5432 **only from `web-sg`**). At startup, each server reads the DB credentials from Secrets Manager using its IAM role.

Each layer accepts traffic only from the layer in front of it: **Internet → alb-sg → web-sg → db-sg**.

---

## What I built

### 1. Networking (Amazon VPC)
- Custom VPC `10.0.0.0/16`, built manually (not with the wizard) to understand each component.
- **4 subnets across 2 Availability Zones:** two public (`10.0.1.0/24`, `10.0.2.0/24`) and two private (`10.0.11.0/24`, `10.0.12.0/24`).
- **Internet Gateway** attached to the VPC.
- **Separate route tables:** `public-rt` (`0.0.0.0/0 → IGW`) for public subnets, and `private-rt` (local route only) for private subnets. The VPC's main route table is left private, so new subnets are private by default.
- Auto-assign public IPv4 enabled only on the public subnets.

### 2. Compute (Amazon EC2)
- **Amazon Linux 2023** on `t3.micro`.
- **Nginx** as a reverse proxy, forwarding `/api/*` and `/health` to the .NET app.
- **ASP.NET Core Web API** published as a self-contained `linux-x64` build and run as a **systemd service** (starts on boot, restarts on failure, runs as a non-root user, logs to `/var/log/cloudlabapi/app.log`).
- **IAM role `cloudlab-ec2-role`** attached through an instance profile, giving each server temporary, auto-rotating AWS credentials (no access keys).
- The first server (`web-1`) is now the **build server**: changes are made there once and captured in a new AMI.

### 3. High availability (ALB + Auto Scaling)
- **Golden AMI:** `cloudlab-web-ami-v1`, then `v2` (adds the CloudWatch agent). Every new server boots ready to serve, with no manual setup and **no secrets in the image**.
- **Launch template** `cloudlab-web-lt` (AMI, `t3.micro`, `web-sg`, IAM instance profile, tags), with **versions**: v1 → v2, and the ASG always uses the default version.
- **Application Load Balancer** `cloudlab-alb`: internet-facing, nodes in both public subnets, listener `HTTP:80 → cloudlab-tg`.
- **Target group** `cloudlab-tg`: health check `GET /health` every 15 s, healthy/unhealthy after 2 checks.
- **Auto Scaling group** `cloudlab-web-asg`: min 2 / max 3, spread across both AZs, **ELB health checks** with a 300 s grace period.
- **Instance refresh** to roll out a new AMI with zero downtime (launch before terminating).

**Tested:**
- Refreshing `/api/info` alternates between the two servers' hostnames (load balancing).
- **Self-healing:** terminating a server, or stopping the app on it, makes the ASG replace it automatically while the site stays up.
- Opening a server's public IP directly times out, because `web-sg` only accepts traffic from the ALB.

### 4. Database (Amazon RDS)
- **PostgreSQL** on `db.t4g.micro` (AWS Graviton / ARM), in a **DB subnet group** of the two private subnets only. **Public access disabled.**
- **Encryption at rest** with AWS KMS (`aws/rds`), **SSL required** for data in transit.
- The API uses **Npgsql** with **connection pooling** (`NpgsqlDataSource`).

### 5. Monitoring and alerting (CloudWatch + SNS)
- **Target-tracking scaling policy** `cpu-target-50`: keeps average CPU near 50%. CloudWatch creates the scale-out and scale-in alarms automatically.
  - **Load-tested with `stress-ng`:** the group scaled **2 → 3** when CPU went above 50%, then back to **2** after CPU stayed below 45% for 15 minutes.
- **Alarm `cloudlab-unhealthy-host`:** `UnHealthyHostCount > 0` for 2 minutes → **SNS topic `cloudlab-alerts` → email**, plus an email when it recovers (OK).
  - Tested by stopping the app on one server, with the ASG's `ReplaceUnhealthy` process temporarily suspended so the alarm could fire.
- **CloudWatch agent** on every server (baked into the AMI):
  - Log groups `cloudlab/app`, `cloudlab/nginx-access`, `cloudlab/nginx-error`, one log stream per instance ID, 7-day retention.
  - Custom metrics in the `CloudLab` namespace: `mem_used_percent` and disk `used_percent`, which EC2 doesn't report on its own.

### 6. Application architecture (ASP.NET Core)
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
- `NpgsqlDataSource` is a **singleton** for connection pooling; services and repositories are **scoped** per request.
- **Parameterized SQL** prevents SQL injection.
- The app **fails fast** at startup if it can't get database settings, and returns **HTTP 503** (with the real error logged, not exposed) if the database is unreachable.

### 7. Security
| Layer | Control |
|---|---|
| Account | MFA on sign-in, AWS Budgets alert |
| Identity | Dedicated IAM user for CLI/Terraform with no console access; servers use an IAM role, never access keys |
| Network | Database in private subnets with no route to the internet and no public IP |
| Firewall: load balancer | `alb-sg`: HTTP 80 from anywhere. The ALB is the **only public entry point** |
| Firewall: web tier | `web-sg`: HTTP 80 **only from `alb-sg`**, SSH 22 from my IP only (`/32`) |
| Firewall: data tier | `db-sg`: PostgreSQL 5432 **only from `web-sg`** (security-group referencing, so new Auto Scaling servers get access automatically) |
| Server | App runs as a non-root user on an internal port; only Nginx is exposed |
| Secrets | DB credentials in **AWS Secrets Manager** (`cloudlab/db`, KMS-encrypted). No password on any server, in the AMI, in `appsettings.json`, or in Git |
| Server identity | **IAM role** `cloudlab-ec2-role`: an inline least-privilege policy (`secretsmanager:GetSecretValue` on `cloudlab/db` only) plus the AWS-managed `CloudWatchAgentServerPolicy` |
| Data in transit | `SSL Mode=Require` between the API and RDS |

### 8. Cost management
- Free-tier-sized resources, an AWS Budgets alert, and **Cost Explorer** (with credits excluded, to see the real usage cost).
- At the end of each session: ASG scaled to 0, ALB deleted (it can't be stopped and bills hourly), RDS stopped. The AMIs, launch template, target group and alarms are kept, so the stack comes back in about 10 minutes.
- No NAT Gateway or Elastic IP, since both bill hourly.

---

## API endpoints

| Endpoint | Description |
|---|---|
| `GET /` | Basic "running" message |
| `GET /health` | Health check used by the ALB target group |
| `GET /version` | The git commit the running image was built from, e.g. `{"version":"bba5ffb..."}` (`"local"` outside Docker) |
| `GET /api/info` | Server hostname, UTC time and environment. Shows which server behind the ALB answered |
| `GET /api/visits` | Records a visit in **RDS PostgreSQL** and returns the total count: `{"totalVisits":2,"server":"ip-10-0-1-65","time":"..."}`. Proves the full browser → ALB → Nginx → API → RDS path |

---

## CI/CD with GitHub Actions

![CI/CD pipeline](docs/cicd-pipeline.png)

| Workflow | Trigger | What it does |
|---|---|---|
| [`ci.yml`](.github/workflows/ci.yml) | Every push to `main` (pull requests: build only) | `dotnet build` → `docker build` with the commit SHA baked in → gets temporary AWS credentials via OIDC → pushes `cloudlabapi:<commit-sha>` to Amazon ECR |
| [`deploy.yml`](.github/workflows/deploy.yml) | Manual **Run workflow** | Downloads the current ECS task definition → swaps only the image → registers a new revision → updates the ECS service and waits for a healthy rolling deployment |

**No AWS access keys are stored in GitHub.** GitHub Actions requests a signed OIDC token, and AWS STS exchanges it for credentials that expire after the job. The IAM role ([cloudlab-cicd](https://github.com/Abdul-Nayeemop/cloudlab-cicd), Terraform) trusts only this repository's `main` branch and can only push to the `cloudlabapi` ECR repository and update the one ECS service.

**Traceability:** the image tag and the `/version` endpoint both show the git commit. After a deploy:

```powershell
curl.exe http://<alb-dns-name>/version     # {"version":"bba5ffbde49a9c172b85f2716e3d98e722c410e8"}
git log -1 --format=%H                     # bba5ffbde49a9c172b85f2716e3d98e722c410e8
```

**Why the deploy is manual:** the ECS stack only exists during lab sessions (it is destroyed afterwards to save cost), so an automatic deploy would fail whenever it is down. Building and pushing stay fully automatic.

**Run it locally with Docker Compose** (API + PostgreSQL, same image as on ECS):

```powershell
copy .env.example .env          # then set POSTGRES_PASSWORD
docker compose up -d --build
curl.exe http://localhost:8080/api/visits
```

---

## How a change reached production (original EC2 version)

Before containers and CI/CD, each release was a manual AMI rollout:

```
1. Change web-1 (deploy a new app version, install or configure software)
2. EC2 → Create image                → cloudlab-web-ami-vN
3. Launch template → new version     → AMI vN, set as default
4. Auto Scaling group → Instance refresh (launch before terminating)
   → new servers from vN replace the old ones, one at a time, with no downtime
```

Deploying a new app version to web-1:

```bash
# On my laptop: build for Linux (output kept OUTSIDE the project folder)
dotnet publish -c Release -r linux-x64 --self-contained true -o ../CloudLabApi-publish
tar -czf cloudlabapi.tar.gz -C ../CloudLabApi-publish .
scp -i cloud-lab-key.pem cloudlabapi.tar.gz ec2-user@<WEB1_PUBLIC_IP>:~/

# On web-1
sudo systemctl stop cloudlabapi
rm -rf ~/cloudlabapi && mkdir ~/cloudlabapi
tar -xzf ~/cloudlabapi.tar.gz -C ~/cloudlabapi
chmod +x ~/cloudlabapi/CloudLabApi
sudo systemctl start cloudlabapi
curl -s http://localhost/health; echo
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
StandardOutput=append:/var/log/cloudlabapi/app.log
StandardError=append:/var/log/cloudlabapi/app.log

[Install]
WantedBy=multi-user.target
```
Only the secret's **name** is in the file; the password is fetched at startup.
</details>

<details>
<summary>CloudWatch agent config: <code>/opt/aws/amazon-cloudwatch-agent/etc/amazon-cloudwatch-agent.json</code></summary>

```json
{
  "agent": { "run_as_user": "root" },
  "logs": {
    "logs_collected": {
      "files": {
        "collect_list": [
          { "file_path": "/var/log/cloudlabapi/app.log", "log_group_name": "cloudlab/app", "log_stream_name": "{instance_id}", "retention_in_days": 7 },
          { "file_path": "/var/log/nginx/access.log", "log_group_name": "cloudlab/nginx-access", "log_stream_name": "{instance_id}", "retention_in_days": 7 },
          { "file_path": "/var/log/nginx/error.log", "log_group_name": "cloudlab/nginx-error", "log_stream_name": "{instance_id}", "retention_in_days": 7 }
        ]
      }
    }
  },
  "metrics": {
    "namespace": "CloudLab",
    "append_dimensions": { "AutoScalingGroupName": "${aws:AutoScalingGroupName}", "InstanceId": "${aws:InstanceId}" },
    "metrics_collected": {
      "mem": { "measurement": ["mem_used_percent"] },
      "disk": { "measurement": ["used_percent"], "resources": ["/"] }
    }
  }
}
```
```bash
sudo dnf install -y amazon-cloudwatch-agent
sudo /opt/aws/amazon-cloudwatch-agent/bin/amazon-cloudwatch-agent-ctl -a fetch-config -m ec2 -s \
  -c file:/opt/aws/amazon-cloudwatch-agent/etc/amazon-cloudwatch-agent.json
sudo systemctl enable amazon-cloudwatch-agent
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
Verified from the instance: reading `cloudlab/db` works, while `list-secrets` and `s3 ls` return **AccessDenied**. The role also has the AWS-managed `CloudWatchAgentServerPolicy` for the CloudWatch agent.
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
| `'ssh' is not recognized` | The OpenSSH folder wasn't in the Windows PATH | Used `C:\Windows\System32\OpenSSH\ssh.exe` and added the folder to PATH |
| SSH `Connection timed out` | The instance was stopped, and its public IP changes on every stop/start | Started the instance and used the new IP (no Elastic IP, to avoid idle charges) |
| `chmod: cannot access 'cloudlabapi'` | Linux is case-sensitive; the binary is `CloudLabApi` | Used the exact file name (and Tab completion) |
| App crashed on start: `Aborted (core dumped)` | Self-contained .NET still needs the ICU globalization library | `sudo dnf install -y libicu` |
| RDS subnet group creation failed | Both selected subnets were in the same AZ (and one was public) | Selected `private-a` and `private-b` across two AZs |
| `dotnet build` compiled files inside `publish/` | New source files were created in the old publish folder inside the project | Moved them to the project root; now publish to a folder **outside** the project |
| New version never reached the server | `scp` was run without `:~/`, so it created a local file named `ec2-user@<ip>` | Re-ran `scp` with `:~/` and checked `git status` before committing |
| Connection string pasted at the shell prompt instead of inside the editor | The `;` characters split it into shell commands, leaving the password in history | Cleared the variables and history; the credential was later moved to Secrets Manager |
| ALB returned **503** | No healthy targets registered in the target group yet | Expected until the Auto Scaling group registered servers |
| "Not secure" warning on the ALB link | The site uses HTTP; there's no certificate yet | Continue to site (HTTPS with ACM is planned) |
| Couldn't change the `web-sg` HTTP rule's source from `0.0.0.0/0` to `alb-sg` | AWS doesn't allow changing an existing CIDR rule into a security-group rule | Deleted the rule and added a new one with `alb-sg` as the source |
| Unhealthy-host alarm never fired | The ASG replaced the broken server (about 1 min) before the alarm's 2-minute window completed | Suspended `ReplaceUnhealthy` for the test, then resumed it |
| No email when the alarm recovered | Only an "In alarm" notification was configured | Added an "OK" notification to the same SNS topic |
| Scale-in alarm shows **In alarm** while idle | The group is at its minimum (2) and CPU is below target, so it can't scale in | Normal for target tracking; no change needed |
| Cost Explorer showed **$0.00** | Credits are subtracted by default | Filtered Charge type to exclude **Credit** to see the real usage cost |
| GitHub Actions: `Not authorized to perform sts:AssumeRoleWithWebIdentity` | GitHub's OIDC subject now includes numeric owner and repo IDs (`repo:Abdul-Nayeemop@223870192/aws-cloud-lab@1474431841:ref:refs/heads/main`), so it didn't match the trust policy | Found the real subject in **CloudTrail** (event `AssumeRoleWithWebIdentity`, User name column) and updated the trust policy in Terraform |
| `curl: (52) Empty reply from server` on a fresh container | `curl` ran before the app finished starting | Waited a few seconds and checked `docker ps` / `docker logs`: the app was fine |
| `docker build` failed: `open Dockerfile: no such file or directory` | Ran from the home folder; the `.` build context means the current folder | `cd` into the project folder first |

---

## Next steps

- [x] Connect the API to RDS with a layered architecture
- [x] Move the database credential to **AWS Secrets Manager**, read via an **IAM role**
- [x] **Application Load Balancer** + **Auto Scaling group** across both AZs, from a golden AMI
- [x] **CloudWatch** target-tracking scaling, alarms with **SNS** email alerts, and centralized logs with the CloudWatch agent
- [ ] **CloudWatch dashboard** and **Logs Insights** queries
- [ ] **HTTPS** with AWS Certificate Manager
- [ ] **CloudTrail** auditing
- [x] Rebuild all infrastructure as code with **Terraform** ([cloudlab-terraform](https://github.com/Abdul-Nayeemop/cloudlab-terraform))
- [x] Containerize with **Docker** and run on **Amazon ECS Fargate** ([cloudlab-ecs](https://github.com/Abdul-Nayeemop/cloudlab-ecs))
- [x] **CI/CD with GitHub Actions** and OIDC: build, push to ECR, deploy to ECS
- [ ] ECR lifecycle policy (keep the last 10 CI images)
- [ ] **AWS Lambda (Python)** to stop resources outside working hours
- [ ] **Systems Manager Session Manager** to replace SSH
- [ ] Secret rotation and a least-privilege database user
- [ ] Upgrade from .NET 9 to **.NET 10 (LTS)**

---

## Tech stack

**AWS:** VPC, EC2, AMIs, launch templates, EC2 Auto Scaling, Elastic Load Balancing (ALB), RDS (PostgreSQL), IAM (users, roles, instance profiles), Secrets Manager, KMS, CloudWatch (metrics, alarms, Logs, agent), SNS, Security Groups, AWS Budgets, Cost Explorer
**Server:** Amazon Linux 2023, Nginx, systemd, CloudWatch agent
**Application:** C#, ASP.NET Core Web API (controllers, services, repositories, DI), Npgsql, AWS SDK for .NET, Git
**Containers & CI/CD:** Docker (multi-stage builds), Docker Compose, Amazon ECR, Amazon ECS Fargate, GitHub Actions, OIDC (IAM web identity federation)
**Infrastructure as Code:** Terraform (S3 remote state, modules, import)

---

**Author:** Abdul Nayeem · [LinkedIn](https://linkedin.com/in/abdul-nayeem-240a452a6)

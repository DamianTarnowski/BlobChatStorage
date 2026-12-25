# mikr.us Deployment Guide 🇵🇱

**Materiał archiwalny.** Ta notatka dotyczy wcześniejszej wersji. Przed uruchomieniem projektu sprawdź [aktualną instrukcję](../README.pl.md) oraz [zakres testów](TESTING.md).

## 💰 Cost Analysis vs Azure Blob Storage

### Azure Blob Storage Costs (Estimated):
```
Hot tier storage: $0.0184/GB/month (~0.07 PLN/GB/month)
Bandwidth out: $0.087/GB (~0.35 PLN/GB)
Operations: $0.0044/10k operations (~0.018 PLN/10k)

Example monthly cost for 100GB + 1TB transfer:
- Storage: 100GB × 0.07 PLN = 7 PLN
- Bandwidth: 1000GB × 0.35 PLN = 350 PLN  
- Operations: 100k × 0.0018 PLN = 0.18 PLN
TOTAL: ~357 PLN/month (just for storage!)
```

### mikr.us VPS Costs:
```
VPS-8 (4 vCPU, 8GB RAM, 200GB NVMe): ~50 PLN/month
+ Additional storage if needed: ~15 PLN/100GB/month
+ Bandwidth: UNLIMITED (huge advantage!)

TOTAL for same usage: ~65 PLN/month
SAVINGS: ~292 PLN/month (82% cheaper!)
```

**Breakeven point:** mikr.us is cheaper już przy ~20GB storage + moderate bandwidth usage! 🎯

---

## 🚀 Step-by-Step Deployment na mikr.us

### 1. Server Setup (VPS-8 or higher recommended)

```bash
# Connect to your mikr.us VPS
ssh root@your-server-ip

# Update system
apt update && apt upgrade -y

# Install required packages
apt install -y curl wget unzip nginx certbot python3-certbot-nginx
```

### 2. Install .NET 9 Runtime

```bash
# Add Microsoft repository
wget https://packages.microsoft.com/config/ubuntu/22.04/packages-microsoft-prod.deb -O packages-microsoft-prod.deb
dpkg -i packages-microsoft-prod.deb
rm packages-microsoft-prod.deb

# Install .NET 9
apt update
apt install -y dotnet-runtime-9.0 aspnetcore-runtime-9.0

# Verify installation
dotnet --version
```

### 3. Setup Application Directory

```bash
# Create application directory
mkdir -p /opt/blobchat
cd /opt/blobchat

# Create storage directory
mkdir -p storage/{uploads,blobs,thumbnails,compressed}
chown -R www-data:www-data storage/

# Create application user
useradd --system --home /opt/blobchat --shell /bin/false blobchat
chown -R blobchat:blobchat /opt/blobchat
```

### 4. Deploy Application

```bash
# Upload your published application to /opt/blobchat/
# You can use scp, rsync, or git clone + dotnet publish

# Example using git (if your repo is public):
git clone https://github.com/your-username/blob-chat.git source
cd source
dotnet publish src/BlobChatStorage.Api -c Release -o /opt/blobchat/app

# Set permissions
chown -R blobchat:blobchat /opt/blobchat/app
chmod +x /opt/blobchat/app/BlobChatStorage.Api
```

### 5. Create Systemd Service

```bash
# Create service file
cat > /etc/systemd/system/blobchat.service << 'EOF'
[Unit]
Description=BlobChat Storage API
After=network.target

[Service]
Type=notify
User=blobchat
Group=blobchat
WorkingDirectory=/opt/blobchat/app
ExecStart=/usr/bin/dotnet BlobChatStorage.Api.dll
Restart=always
RestartSec=10
TimeoutStopSec=90
KillMode=mixed
SyslogIdentifier=blobchat
Environment=ASPNETCORE_ENVIRONMENT=Production
Environment=ASPNETCORE_URLS=http://localhost:5000

[Install]
WantedBy=multi-user.target
EOF

# Enable and start service
systemctl daemon-reload
systemctl enable blobchat
systemctl start blobchat

# Check status
systemctl status blobchat
```

### 6. Configure Nginx Reverse Proxy

```bash
# Create nginx config
cat > /etc/nginx/sites-available/blobchat << 'EOF'
server {
    listen 80;
    server_name your-domain.com www.your-domain.com;
    
    # Redirect HTTP to HTTPS
    return 301 https://$server_name$request_uri;
}

server {
    listen 443 ssl http2;
    server_name your-domain.com www.your-domain.com;
    
    # SSL configuration (certbot will fill this)
    ssl_certificate /etc/letsencrypt/live/your-domain.com/fullchain.pem;
    ssl_certificate_key /etc/letsencrypt/live/your-domain.com/privkey.pem;
    
    # Upload size limits
    client_max_body_size 1G;
    client_body_timeout 300s;
    client_header_timeout 300s;
    
    # Proxy to .NET application
    location / {
        proxy_pass http://localhost:5000;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection 'upgrade';
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_cache_bypass $http_upgrade;
        proxy_read_timeout 300s;
    }
    
    # SignalR WebSocket support
    location /uploadHub {
        proxy_pass http://localhost:5000;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection "upgrade";
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
    }
    
    # Security headers
    add_header X-Frame-Options "SAMEORIGIN" always;
    add_header X-Content-Type-Options "nosniff" always;
    add_header X-XSS-Protection "1; mode=block" always;
    add_header Strict-Transport-Security "max-age=63072000" always;
}
EOF

# Enable site
ln -s /etc/nginx/sites-available/blobchat /etc/nginx/sites-enabled/
nginx -t
systemctl reload nginx
```

### 7. Setup SSL Certificate

```bash
# Get Let's Encrypt certificate
certbot --nginx -d your-domain.com -d www.your-domain.com

# Test renewal
certbot renew --dry-run
```

### 8. Configure Firewall

```bash
# Install ufw if not present
apt install -y ufw

# Configure firewall
ufw default deny incoming
ufw default allow outgoing
ufw allow ssh
ufw allow 'Nginx Full'
ufw enable
```

### 9. Setup Monitoring & Maintenance

```bash
# Create log rotation
cat > /etc/logrotate.d/blobchat << 'EOF'
/var/log/syslog {
    daily
    missingok
    rotate 14
    compress
    delaycompress
    notifempty
    postrotate
        systemctl reload rsyslog
    endscript
}
EOF

# Create backup script
cat > /opt/blobchat/backup.sh << 'EOF'
#!/bin/bash
BACKUP_DIR="/opt/blobchat/backups"
DATE=$(date +%Y%m%d_%H%M%S)

mkdir -p $BACKUP_DIR

# Backup SQLite database
cp /opt/blobchat/storage/blobs.db $BACKUP_DIR/blobs_$DATE.db

# Compress old backups
find $BACKUP_DIR -name "*.db" -mtime +7 -exec gzip {} \;

# Remove backups older than 30 days
find $BACKUP_DIR -name "*.gz" -mtime +30 -delete

echo "Backup completed: blobs_$DATE.db"
EOF

chmod +x /opt/blobchat/backup.sh

# Setup cron for automatic backups
echo "0 2 * * * /opt/blobchat/backup.sh >> /var/log/blobchat-backup.log 2>&1" | crontab -
```

---

## 🔧 Production Configuration

### Environment Variables

```bash
# Edit service environment
systemctl edit blobchat

# Add in the override file:
[Service]
Environment=ASPNETCORE_ENVIRONMENT=Production
Environment=ASPNETCORE_URLS=http://localhost:5000
Environment=STORAGE_PATH=/opt/blobchat/storage
Environment=CONNECTION_STRING=Data Source=/opt/blobchat/storage/blobs.db
Environment=MAX_FILE_SIZE=1073741824
Environment=ALLOWED_ORIGINS=https://your-chat-app.com
```

### Performance Tuning

```bash
# Increase file limits for nginx
echo "worker_rlimit_nofile 65535;" >> /etc/nginx/nginx.conf

# Add to http block in nginx.conf:
# client_body_buffer_size 16K;
# client_header_buffer_size 1k;
# large_client_header_buffers 4 8k;
# client_max_body_size 1G;

# Optimize systemd service
systemctl edit blobchat

# Add:
[Service]
LimitNOFILE=65535
Environment=DOTNET_gcServer=1
Environment=DOTNET_gcConcurrent=1
```

### Storage Management

```bash
# Create storage cleanup script
cat > /opt/blobchat/cleanup.sh << 'EOF'
#!/bin/bash
# Remove upload sessions older than 7 days
find /opt/blobchat/storage/uploads -name "*.tmp" -mtime +7 -delete

# Compress old thumbnails (optional)
find /opt/blobchat/storage/thumbnails -name "*.webp" -mtime +30 -exec gzip {} \;

echo "Cleanup completed: $(date)"
EOF

chmod +x /opt/blobchat/cleanup.sh

# Run cleanup daily
echo "0 3 * * * /opt/blobchat/cleanup.sh >> /var/log/blobchat-cleanup.log 2>&1" | crontab -
```

---

## 📊 Monitoring & Health Checks

### Simple Health Check Script

```bash
cat > /opt/blobchat/health-check.sh << 'EOF'
#!/bin/bash
HEALTH_URL="http://localhost:5000/"
RESPONSE=$(curl -s -o /dev/null -w "%{http_code}" $HEALTH_URL)

if [ $RESPONSE != "200" ]; then
    echo "$(date): Health check failed with code $RESPONSE" >> /var/log/blobchat-health.log
    systemctl restart blobchat
    sleep 30
    
    # Check again after restart
    RESPONSE2=$(curl -s -o /dev/null -w "%{http_code}" $HEALTH_URL)
    if [ $RESPONSE2 != "200" ]; then
        echo "$(date): CRITICAL: Service still down after restart!" >> /var/log/blobchat-health.log
        # Here you could send email/SMS alert
    fi
else
    echo "$(date): Health check OK" >> /var/log/blobchat-health.log
fi
EOF

chmod +x /opt/blobchat/health-check.sh

# Run health check every 5 minutes
echo "*/5 * * * * /opt/blobchat/health-check.sh" | crontab -
```

### Resource Monitoring

```bash
# Simple resource monitor
cat > /opt/blobchat/monitor.sh << 'EOF'
#!/bin/bash
LOG_FILE="/var/log/blobchat-resources.log"

CPU_USAGE=$(top -bn1 | grep "Cpu(s)" | awk '{print $2}' | awk -F'%' '{print $1}')
MEMORY_USAGE=$(free | grep '^Mem' | awk '{printf "%.1f", $3/$2 * 100.0}')
DISK_USAGE=$(df /opt/blobchat | tail -1 | awk '{print $5}' | sed 's/%//')

echo "$(date): CPU: ${CPU_USAGE}%, Memory: ${MEMORY_USAGE}%, Disk: ${DISK_USAGE}%" >> $LOG_FILE

# Alert if usage is high
if (( $(echo "$CPU_USAGE > 80" | bc -l) )); then
    echo "$(date): WARNING: High CPU usage: ${CPU_USAGE}%" >> $LOG_FILE
fi

if (( $(echo "$MEMORY_USAGE > 85" | bc -l) )); then
    echo "$(date): WARNING: High memory usage: ${MEMORY_USAGE}%" >> $LOG_FILE
fi

if [ $DISK_USAGE -gt 90 ]; then
    echo "$(date): WARNING: High disk usage: ${DISK_USAGE}%" >> $LOG_FILE
fi
EOF

chmod +x /opt/blobchat/monitor.sh

# Run every hour
echo "0 * * * * /opt/blobchat/monitor.sh" | crontab -
```

---

## 🚨 Troubleshooting Common Issues

### Service Won't Start
```bash
# Check logs
journalctl -u blobchat -f

# Check permissions
ls -la /opt/blobchat/app/
chown -R blobchat:blobchat /opt/blobchat/

# Check .NET runtime
dotnet --list-runtimes
```

### High Memory Usage
```bash
# Monitor memory usage
watch -n 1 'free -m && ps aux --sort=-%mem | head -10'

# Restart service if needed
systemctl restart blobchat
```

### Disk Space Issues
```bash
# Check storage usage
du -sh /opt/blobchat/storage/*

# Manual cleanup
/opt/blobchat/cleanup.sh

# Check for large files
find /opt/blobchat/storage -size +100M -ls
```

---

## ✅ Final Checklist

- [ ] Application deployed and running
- [ ] Nginx reverse proxy configured
- [ ] SSL certificate installed
- [ ] Firewall configured
- [ ] Backup script setup
- [ ] Health checks enabled
- [ ] Resource monitoring active
- [ ] Log rotation configured
- [ ] Storage cleanup scheduled
- [ ] Domain DNS pointed to server

**Your BlobChat Storage is now production-ready na mikr.us!** 🎉

---

*Total setup time: ~2-3 hours*
*Monthly cost: ~50-120 PLN (vs ~350+ PLN for Azure)*
*Savings: 70-85% vs cloud providers!* 💰
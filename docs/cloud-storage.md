# 可选的账号备份服务

服务器使用 Node 24。进入 server 运行 npm ci --ignore-scripts 和 node test.mjs。使用独立低权限账号 timetrace。systemd 单元见 server/timetrace.service，代码位于 /opt/timetrace/server，SQLite 位于 /var/lib/timetrace/history.sqlite。/etc/timetrace/smtp.env 由 root 管理并限制为 0600，包含 SMTP_HOST、SMTP_USER、SMTP_PASS、MAIL_FROM，使用 465 隐式 TLS。

首次部署时，在 root 专用的 /etc/timetrace 目录生成 backup-master.key。使用 openssl rand -out /etc/timetrace/backup-master.key 32 生成 32 字节二进制随机密钥，权限设为 0600。仅在确认没有既有主密钥和备份库时生成。systemd 通过 LoadCredential 将主密钥交给进程。将主密钥加密备份至独立位置并定期验证恢复。保留原主密钥，重装、恢复数据库或轮换 SMTP 凭据时无需生成新主密钥。此前 AWS KMS 包装的密钥需要单独迁移，此版本不能直接打开。

服务端接收快照，每个账号独立生成数据密钥，使用 AES-256-GCM 加密快照。服务器主密钥使用 AES-256-GCM 包装数据密钥，绑定账号 ID。SQLite 保存加密数据、包装后的密钥、邮箱与 scrypt 密码摘要。邮箱重置只更新登录凭据。主密钥和数据库一并泄露时，备份可被解密。

服务只监听 127.0.0.1:8787。配置 HTTPS 反向代理、有效证书、按客户端 IP 限流和 256 MiB 请求上限，关闭请求正文落盘缓存与敏感日志。后端按连接地址限流，代理后共享限额。验证码驻内存。SQLite 仅保存会话令牌摘要，会话跨服务重启保留，主动退出或密码重置时撤销。大快照处理需要多倍内存，适合小规模试用。上线前验证邮件投递、资源上限、访问控制与灾备。
注册和重置接受 6 至 256 个字符的密码。桌面注册和重置要求再次输入密码并在客户端检查一致性。
注册及密码重置共用每邮箱 120 秒的验证码重发间隔。SQLite 持久化冷却期限，提前请求返回 429 和 Retry-After，桌面端显示倒计时。

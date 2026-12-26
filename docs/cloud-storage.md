# 可选的账号备份服务

单机部署，使用 Node 24，进入 server 后运行 npm ci --ignore-scripts 和 node test.mjs。使用独立低权限用户运行 node start.mjs。DATABASE 指向仓库外持久卷上的 SQLite 文件，目录仅服务用户可读写。通过服务管理器注入 SMTP_HOST、SMTP_USER、SMTP_PASS、MAIL_FROM（465 隐式 TLS）和 AWS_REGION、KMS_KEY（对称密钥 ARN）。实例角色仅授权目标密钥的 kms:GenerateDataKeyWithoutPlaintext 和 kms:Decrypt，限制加密上下文 TimeTrace 为账号 ID。保留原 KMS 密钥并定期验证数据库恢复。

仅监听本机 8787。上线前在同机配置 HTTPS 反向代理、有效证书、按客户端 IP 限流和请求上限 256 MiB，关闭请求正文落盘缓存与敏感日志。当前后端按连接地址限流，代理后共享限额。会话和验证码驻内存，重启失效。大快照处理需要多倍内存，仅适合小规模试用。上线前需实测邮件、KMS、资源上限、访问控制与灾备，并明确云端删除和保留规则。

服务端接收明文快照，每个账号单独生成数据密钥，使用 AES-256-GCM 和随机 IV 加密，账号 ID 为附加认证数据。数据库保留邮箱、scrypt 密码摘要和 KMS 包装的密钥。邮箱重置只更新登录凭据并使旧会话无法继续读写。服务具备解密权限，邮箱失守可能导致历史泄露。

# Security policy

Report vulnerabilities through the repository's [private vulnerability reporting](https://github.com/ranouf/ConcurrencyGuard/security) when available. Do not include credentials, SQL connection strings, or exploit details in public issues.

ConcurrencyGuard does not provide authentication or authorization. Apply your application's normal access controls to protected endpoints. Conditional request filters should run only after authorization, and failures must not expose raw tokens or database details.

# SafePermit

## Platform
Web; responsive HTML/CSS/vanilla JavaScript. No backend or database in this phase.

## Users and purpose
A permit-to-work system installed for one company. Admin manages employees and locations. Supervisor
assigns work and reviews operational readiness; Worker prepares a permit; Safety Officer reviews safety;
Admin makes the final approval. Approval and permission to start work are separate stages.

## Confirmed workflow decisions
On 2026-11-02 the user confirmed: a supervisor assigns multiple named workers to a task, and each worker
prepares a separate permit. Keep the existing four-step permit wizard and ordered review stages.
Workers must be able to report unsafe work and stop their own active permit; stopping is not resumption.
Existing HSE controlled resume and separate activation remain. Preserve existing records and histories.

## Constraints
Preserve the existing design, routes, logo, motion, bilingual presentation and company roles. No React,
framework, npm runtime dependencies, database restoration, bulk storage reset or invented safety evidence.
Browser-local records remain a prototype, not server authorization or an industrial safety certification.

## Open decisions
Production resource authorization, deployment and site-specific HSE acceptance are outside this phase.

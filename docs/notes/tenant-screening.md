# Tenant screening with public criminal records

**Status** · Future feature idea

Explore a criminal background check as one part of tenant screening for a submitted rental application. The check would use legally available public records, such as official court records. Research which jurisdictions publish reliable case outcomes and whether a housing-screening provider can offer a public-records-only check through the proposed [tenant screening provider boundary](../architecture/ADR-0001-tenant-screening-provider-boundary.md).

## Records and accuracy

- Verify that a record belongs to the applicant using multiple identifiers. Show which sources were checked and flag incomplete coverage or uncertain matches for review.
- Verify the case outcome with an authoritative source. Treat an arrest entry as a lead to verify the outcome. Exclude arrest-only records from rental decisions and keep dismissals, acquittals, and convictions distinct.
- Exclude sealed, expunged, and otherwise restricted records. Give applicants a way to dispute errors. [FTC guidance for tenant screening companies](https://www.ftc.gov/business-guidance/resources/what-tenant-background-screening-companies-need-know-about-fair-credit-reporting-act)

## Questions before implementation

- Where can landlords request and use these records, and at what stage of the application? Review federal, state, and local rules for the property's jurisdiction.
- What obligations would Property Peace take on if it compiled public records and supplied them to landlords? A tenant background report can be subject to the Fair Credit Reporting Act even when its source records are public. Confirm responsibilities for permissible purpose, applicant disclosures and authorization, disputes, and adverse-action notices. [FTC guidance for landlords](https://www.ftc.gov/business-guidance/resources/using-consumer-reports-what-landlords-need-know) · [FTC guidance for tenant screening companies](https://www.ftc.gov/business-guidance/resources/what-tenant-background-screening-companies-need-know-about-fair-credit-reporting-act)

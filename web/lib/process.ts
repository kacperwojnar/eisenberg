// Plain-English names for the steps of the reinterpretation process.
export const processStates: Record<string, string> = {
  Interpreting: "Interpreting the changed form",
  AwaitingReview: "Waiting for you to review the draft",
  Migrating: "Working out the record migration",
  AwaitingMigrationReview: "Waiting for you to review the record migration",
  Publishing: "Publishing the new model",
  Completed: "Completed",
  Rejected: "Rejected",
  Failed: "Failed",
  TimedOut: "Timed out",
};

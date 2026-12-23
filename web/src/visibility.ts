// Main edition only. Keep user preferences and saved plans portable between editions.
export const hiddenFeatures: readonly string[] = ['farm', 'farm_shiny', 'workshop']
export const visibleFeature = (key: string) => !hiddenFeatures.includes(key)

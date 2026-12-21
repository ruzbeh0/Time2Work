# Leisure destinations

Under **Shopping and Leisure**, set separate chances for residents and tourists to start a district outing. Presets start with the same estimates. Existing ordinary activity sliders remain relative weights, combined with the hourly profile and citizen preferences.

| Day | Residents | Tourists |
| --- | ---: | ---: |
| Monday through Thursday | 2% | 15% |
| Friday or average day | 2.5% | 16% |
| Saturday | 3% | 18% |
| Sunday | 3.5% | 18% |

The chance applies once per new leisure decision. Tourist attractions get the first share of the roll. For example, a 30% attraction chance leaves up to 70% for districts. The remaining time before the next obligation scales the district share.

| Hours available | Fraction of base chance |
| --- | ---: |
| Under 1 | 0% |
| 1 to under 2 | 25% |
| 2 to under 3 | 60% |
| 3 to under 4 | 85% |
| At least 4 | 100% |

When there are no open districts with providers, RT uses ordinary demand. Availability comes from the game's district counters. Individual venue capacity, service and route checks still apply during pathfinding, so a search can fail. A regular park and a park district have separate controls. Setting district demand to zero leaves existing visits free to finish.

Ordinary searches require the requested category outside districts. An event bonus applies only to a matching provider. A district request can choose a different type inside an open district, and later stops follow the game's district and amenity rules. Meetings and travel retain their separate handling.

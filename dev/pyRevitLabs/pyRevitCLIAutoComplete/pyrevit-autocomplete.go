package main

import "github.com/posener/complete"

func main() {
	pyrevit := complete.Command{
		Sub: complete.Commands{
			"wiki": complete.Command{
				Sub: complete.Commands{},
				Flags: complete.Flags{
					"--help": complete.PredictNothing,
				},
			},
			"blog": complete.Command{
				Sub: complete.Commands{},
				Flags: complete.Flags{
					"--help": complete.PredictNothing,
				},
			},
			"docs": complete.Command{
				Sub: complete.Commands{},
				Flags: complete.Flags{
					"--help": complete.PredictNothing,
				},
			},
			"source": complete.Command{
				Sub: complete.Commands{},
				Flags: complete.Flags{
					"--help": complete.PredictNothing,
				},
			},
			"youtube": complete.Command{
				Sub: complete.Commands{},
				Flags: complete.Flags{
					"--help": complete.PredictNothing,
				},
			},
			"support": complete.Command{
				Sub: complete.Commands{},
				Flags: complete.Flags{
					"--help": complete.PredictNothing,
				},
			},
			"env": complete.Command{
				Sub: complete.Commands{
					"path": complete.Command{
						Sub: complete.Commands{
							"list": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log":   complete.PredictNothing,
									"--scope": complete.PredictNothing,
								},
							},
							"ensure": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--first": complete.PredictNothing,
									"--log":   complete.PredictNothing,
									"--scope": complete.PredictNothing,
								},
							},
							"remove": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log":   complete.PredictNothing,
									"--scope": complete.PredictNothing,
								},
							},
							"which": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--help": complete.PredictNothing,
						},
					},
				},
				Flags: complete.Flags{
					"--help":   complete.PredictNothing,
					"--json":   complete.PredictNothing,
					"--log":    complete.PredictNothing,
					"--redact": complete.PredictNothing,
				},
			},
			"update": complete.Command{
				Sub: complete.Commands{},
				Flags: complete.Flags{
					"--help": complete.PredictNothing,
					"--log":  complete.PredictNothing,
				},
			},
			"clone": complete.Command{
				Sub: complete.Commands{},
				Flags: complete.Flags{
					"--branch":   complete.PredictNothing,
					"--dest":     complete.PredictNothing,
					"--help":     complete.PredictNothing,
					"--image":    complete.PredictNothing,
					"--log":      complete.PredictNothing,
					"--password": complete.PredictNothing,
					"--skip-bin": complete.PredictNothing,
					"--source":   complete.PredictNothing,
					"--token":    complete.PredictNothing,
					"--username": complete.PredictNothing,
				},
			},
			"clones": complete.Command{
				Sub: complete.Commands{
					"info": complete.Command{
						Sub:   complete.Commands{},
						Flags: complete.Flags{},
					},
					"open": complete.Command{
						Sub:   complete.Commands{},
						Flags: complete.Flags{},
					},
					"add": complete.Command{
						Sub: complete.Commands{
							"this": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--force": complete.PredictNothing,
									"--log":   complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--force": complete.PredictNothing,
							"--log":   complete.PredictNothing,
						},
					},
					"forget": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--all": complete.PredictNothing,
							"--log": complete.PredictNothing,
						},
					},
					"rename": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"delete": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--all":          complete.PredictNothing,
							"--clearconfigs": complete.PredictNothing,
							"--log":          complete.PredictNothing,
						},
					},
					"branch": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"version": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"commit": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"origin": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--log":   complete.PredictNothing,
							"--reset": complete.PredictNothing,
						},
					},
					"update": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--all":      complete.PredictNothing,
							"--log":      complete.PredictNothing,
							"--password": complete.PredictNothing,
							"--skip-bin": complete.PredictNothing,
							"--token":    complete.PredictNothing,
							"--username": complete.PredictNothing,
						},
					},
					"deployments": complete.Command{
						Sub:   complete.Commands{},
						Flags: complete.Flags{},
					},
					"engines": complete.Command{
						Sub:   complete.Commands{},
						Flags: complete.Flags{},
					},
				},
				Flags: complete.Flags{
					"--help": complete.PredictNothing,
				},
			},
			"attach": complete.Command{
				Sub: complete.Commands{
					"default": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--allusers":  complete.PredictNothing,
							"--attached":  complete.PredictNothing,
							"--installed": complete.PredictNothing,
							"--log":       complete.PredictNothing,
						},
					},
				},
				Flags: complete.Flags{
					"--allusers":  complete.PredictNothing,
					"--attached":  complete.PredictNothing,
					"--help":      complete.PredictNothing,
					"--installed": complete.PredictNothing,
					"--log":       complete.PredictNothing,
				},
			},
			"attached": complete.Command{
				Sub: complete.Commands{},
				Flags: complete.Flags{
					"--help": complete.PredictNothing,
				},
			},
			"switch": complete.Command{
				Sub: complete.Commands{},
				Flags: complete.Flags{
					"--help": complete.PredictNothing,
				},
			},
			"detach": complete.Command{
				Sub: complete.Commands{},
				Flags: complete.Flags{
					"--all":  complete.PredictNothing,
					"--help": complete.PredictNothing,
					"--log":  complete.PredictNothing,
				},
			},
			"extend": complete.Command{
				Sub: complete.Commands{
					"ui": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--branch":              complete.PredictNothing,
							"--dest":                complete.PredictNothing,
							"--log":                 complete.PredictNothing,
							"--password":            complete.PredictNothing,
							"--persist-credentials": complete.PredictNothing,
							"--token":               complete.PredictNothing,
							"--username":            complete.PredictNothing,
						},
					},
					"lib": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--branch":              complete.PredictNothing,
							"--dest":                complete.PredictNothing,
							"--log":                 complete.PredictNothing,
							"--password":            complete.PredictNothing,
							"--persist-credentials": complete.PredictNothing,
							"--token":               complete.PredictNothing,
							"--username":            complete.PredictNothing,
						},
					},
				},
				Flags: complete.Flags{
					"--branch":              complete.PredictNothing,
					"--dest":                complete.PredictNothing,
					"--help":                complete.PredictNothing,
					"--log":                 complete.PredictNothing,
					"--password":            complete.PredictNothing,
					"--persist-credentials": complete.PredictNothing,
					"--token":               complete.PredictNothing,
					"--username":            complete.PredictNothing,
				},
			},
			"extensions": complete.Command{
				Sub: complete.Commands{
					"search": complete.Command{
						Sub:   complete.Commands{},
						Flags: complete.Flags{},
					},
					"info": complete.Command{
						Sub:   complete.Commands{},
						Flags: complete.Flags{},
					},
					"help": complete.Command{
						Sub:   complete.Commands{},
						Flags: complete.Flags{},
					},
					"open": complete.Command{
						Sub:   complete.Commands{},
						Flags: complete.Flags{},
					},
					"delete": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"origin": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--log":   complete.PredictNothing,
							"--reset": complete.PredictNothing,
						},
					},
					"paths": complete.Command{
						Sub: complete.Commands{
							"add": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"forget": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--all": complete.PredictNothing,
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--help": complete.PredictNothing,
							"--log":  complete.PredictNothing,
						},
					},
					"enable": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"disable": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"sources": complete.Command{
						Sub: complete.Commands{
							"add": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"forget": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--all": complete.PredictNothing,
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--help": complete.PredictNothing,
							"--log":  complete.PredictNothing,
						},
					},
					"update": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--all":      complete.PredictNothing,
							"--check":    complete.PredictNothing,
							"--log":      complete.PredictNothing,
							"--password": complete.PredictNothing,
							"--token":    complete.PredictNothing,
							"--username": complete.PredictNothing,
						},
					},
				},
				Flags: complete.Flags{
					"--help": complete.PredictNothing,
					"--log":  complete.PredictNothing,
				},
			},
			"releases": complete.Command{
				Sub: complete.Commands{
					"latest": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--notes": complete.PredictNothing,
							"--pre":   complete.PredictNothing,
						},
					},
					"open": complete.Command{
						Sub: complete.Commands{
							"latest": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--pre": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--pre": complete.PredictNothing,
						},
					},
					"download": complete.Command{
						Sub: complete.Commands{
							"installer": complete.Command{
								Sub: complete.Commands{
									"latest": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--admin": complete.PredictNothing,
											"--dest":  complete.PredictNothing,
											"--pre":   complete.PredictNothing,
										},
									},
								},
								Flags: complete.Flags{
									"--admin": complete.PredictNothing,
									"--dest":  complete.PredictNothing,
									"--pre":   complete.PredictNothing,
								},
							},
							"archive": complete.Command{
								Sub: complete.Commands{
									"latest": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--dest": complete.PredictNothing,
											"--pre":  complete.PredictNothing,
										},
									},
								},
								Flags: complete.Flags{
									"--dest": complete.PredictNothing,
									"--pre":  complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{},
					},
				},
				Flags: complete.Flags{
					"--help":  complete.PredictNothing,
					"--notes": complete.PredictNothing,
					"--pre":   complete.PredictNothing,
				},
			},
			"revits": complete.Command{
				Sub: complete.Commands{
					"killall": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"fileinfo": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--csv": complete.PredictNothing,
							"--rfa": complete.PredictNothing,
							"--rft": complete.PredictNothing,
							"--rte": complete.PredictNothing,
							"--rvt": complete.PredictNothing,
						},
					},
				},
				Flags: complete.Flags{
					"--csv":       complete.PredictNothing,
					"--help":      complete.PredictNothing,
					"--installed": complete.PredictNothing,
					"--log":       complete.PredictNothing,
					"--supported": complete.PredictNothing,
				},
			},
			"run": complete.Command{
				Sub: complete.Commands{
					"commands": complete.Command{
						Sub:   complete.Commands{},
						Flags: complete.Flags{},
					},
				},
				Flags: complete.Flags{
					"--allowdialogs": complete.PredictNothing,
					"--clone":        complete.PredictNothing,
					"--help":         complete.PredictNothing,
					"--import":       complete.PredictNothing,
					"--inputs":       complete.PredictNothing,
					"--inputs-file":  complete.PredictNothing,
					"--models":       complete.PredictNothing,
					"--purge":        complete.PredictNothing,
					"--revit":        complete.PredictNothing,
				},
			},
			"launch": complete.Command{
				Sub: complete.Commands{
					"default": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--filelogging": complete.PredictNothing,
							"--isolated":    complete.PredictNothing,
							"--language":    complete.PredictNothing,
							"--log":         complete.PredictNothing,
						},
					},
				},
				Flags: complete.Flags{
					"--filelogging": complete.PredictNothing,
					"--help":        complete.PredictNothing,
					"--isolated":    complete.PredictNothing,
					"--language":    complete.PredictNothing,
					"--log":         complete.PredictNothing,
				},
			},
			"agent": complete.Command{
				Sub: complete.Commands{
					"status": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--help": complete.PredictNothing,
							"--json": complete.PredictNothing,
						},
					},
					"context": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--help":  complete.PredictNothing,
							"--revit": complete.PredictNothing,
						},
					},
					"capture": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--document":  complete.PredictNothing,
							"--help":      complete.PredictNothing,
							"--mode":      complete.PredictNothing,
							"--out":       complete.PredictNothing,
							"--revit":     complete.PredictNothing,
							"--title":     complete.PredictNothing,
							"--view-type": complete.PredictNothing,
							"--width":     complete.PredictNothing,
						},
					},
					"inspect": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--document":      complete.PredictNothing,
							"--help":          complete.PredictNothing,
							"--no-parameters": complete.PredictNothing,
							"--revit":         complete.PredictNothing,
							"--title":         complete.PredictNothing,
						},
					},
					"new-project": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--help":     complete.PredictNothing,
							"--revit":    complete.PredictNothing,
							"--template": complete.PredictNothing,
							"--title":    complete.PredictNothing,
						},
					},
					"new-family": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--help":  complete.PredictNothing,
							"--revit": complete.PredictNothing,
							"--title": complete.PredictNothing,
						},
					},
					"open": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--help":  complete.PredictNothing,
							"--revit": complete.PredictNothing,
							"--title": complete.PredictNothing,
						},
					},
					"lookup": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--help":  complete.PredictNothing,
							"--revit": complete.PredictNothing,
						},
					},
					"run": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--document":  complete.PredictNothing,
							"--engine":    complete.PredictNothing,
							"--help":      complete.PredictNothing,
							"--inputs":    complete.PredictNothing,
							"--mode":      complete.PredictNothing,
							"--revit":     complete.PredictNothing,
							"--timeout":   complete.PredictNothing,
							"--title":     complete.PredictNothing,
							"--workspace": complete.PredictNothing,
						},
					},
					"runs": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--help":  complete.PredictNothing,
							"--limit": complete.PredictNothing,
						},
					},
					"show": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--help": complete.PredictNothing,
						},
					},
					"log": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--help":  complete.PredictNothing,
							"--revit": complete.PredictNothing,
							"--tail":  complete.PredictNothing,
						},
					},
					"session": complete.Command{
						Sub: complete.Commands{
							"status": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--help":  complete.PredictNothing,
									"--revit": complete.PredictNothing,
								},
							},
							"pause": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--help":  complete.PredictNothing,
									"--revit": complete.PredictNothing,
								},
							},
							"end": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--help":  complete.PredictNothing,
									"--revit": complete.PredictNothing,
								},
							},
							"request": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--help":   complete.PredictNothing,
									"--reason": complete.PredictNothing,
									"--revit":  complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--help":  complete.PredictNothing,
							"--revit": complete.PredictNothing,
						},
					},
					"record": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--help":                complete.PredictNothing,
							"--max-duration":        complete.PredictNothing,
							"--max-events":          complete.PredictNothing,
							"--max-screenshots":     complete.PredictNothing,
							"--no-screenshots":      complete.PredictNothing,
							"--reason":              complete.PredictNothing,
							"--revit":               complete.PredictNothing,
							"--screenshot-interval": complete.PredictNothing,
						},
					},
					"recordings": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--help":  complete.PredictNothing,
							"--limit": complete.PredictNothing,
						},
					},
					"setup": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--client": complete.PredictNothing,
							"--force":  complete.PredictNothing,
							"--help":   complete.PredictNothing,
							"--json":   complete.PredictNothing,
							"--log":    complete.PredictNothing,
						},
					},
					"skills": complete.Command{
						Sub: complete.Commands{
							"install": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--force":  complete.PredictNothing,
									"--help":   complete.PredictNothing,
									"--log":    complete.PredictNothing,
									"--path":   complete.PredictNothing,
									"--prefix": complete.PredictNothing,
									"--scope":  complete.PredictNothing,
									"--target": complete.PredictNothing,
								},
							},
							"status": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--help":   complete.PredictNothing,
									"--json":   complete.PredictNothing,
									"--path":   complete.PredictNothing,
									"--scope":  complete.PredictNothing,
									"--target": complete.PredictNothing,
								},
							},
							"uninstall": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--force":  complete.PredictNothing,
									"--help":   complete.PredictNothing,
									"--path":   complete.PredictNothing,
									"--scope":  complete.PredictNothing,
									"--target": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--help": complete.PredictNothing,
						},
					},
				},
				Flags: complete.Flags{
					"--help": complete.PredictNothing,
				},
			},
			"mcp": complete.Command{
				Sub: complete.Commands{
					"install": complete.Command{
						Sub: complete.Commands{
							"claude": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log":     complete.PredictNothing,
									"--project": complete.PredictNothing,
								},
							},
							"codex": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log":     complete.PredictNothing,
									"--project": complete.PredictNothing,
								},
							},
							"chatgpt": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log":     complete.PredictNothing,
									"--project": complete.PredictNothing,
								},
							},
							"cursor": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log":     complete.PredictNothing,
									"--project": complete.PredictNothing,
								},
							},
							"vscode": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log":     complete.PredictNothing,
									"--project": complete.PredictNothing,
								},
							},
							"opencode": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log":     complete.PredictNothing,
									"--project": complete.PredictNothing,
								},
							},
							"copilot": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log":     complete.PredictNothing,
									"--project": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--log":     complete.PredictNothing,
							"--project": complete.PredictNothing,
						},
					},
					"uninstall": complete.Command{
						Sub: complete.Commands{
							"claude": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log":     complete.PredictNothing,
									"--project": complete.PredictNothing,
								},
							},
							"codex": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log":     complete.PredictNothing,
									"--project": complete.PredictNothing,
								},
							},
							"chatgpt": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log":     complete.PredictNothing,
									"--project": complete.PredictNothing,
								},
							},
							"cursor": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log":     complete.PredictNothing,
									"--project": complete.PredictNothing,
								},
							},
							"vscode": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log":     complete.PredictNothing,
									"--project": complete.PredictNothing,
								},
							},
							"opencode": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log":     complete.PredictNothing,
									"--project": complete.PredictNothing,
								},
							},
							"copilot": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log":     complete.PredictNothing,
									"--project": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--all":     complete.PredictNothing,
							"--log":     complete.PredictNothing,
							"--owned":   complete.PredictNothing,
							"--project": complete.PredictNothing,
						},
					},
				},
				Flags: complete.Flags{
					"--help":  complete.PredictNothing,
					"--revit": complete.PredictNothing,
				},
			},
			"caches": complete.Command{
				Sub: complete.Commands{
					"bim360": complete.Command{
						Sub: complete.Commands{
							"clear": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--all":   complete.PredictNothing,
									"--force": complete.PredictNothing,
									"--log":   complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{},
					},
				},
				Flags: complete.Flags{
					"--help": complete.PredictNothing,
				},
			},
			"config": complete.Command{
				Sub: complete.Commands{},
				Flags: complete.Flags{
					"--from": complete.PredictNothing,
					"--help": complete.PredictNothing,
					"--log":  complete.PredictNothing,
				},
			},
			"configs": complete.Command{
				Sub: complete.Commands{
					"bincache": complete.Command{
						Sub: complete.Commands{
							"enable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"disable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"checkupdates": complete.Command{
						Sub: complete.Commands{
							"enable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"disable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"autoupdate": complete.Command{
						Sub: complete.Commands{
							"enable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"disable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"rocketmode": complete.Command{
						Sub: complete.Commands{
							"enable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"disable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"logs": complete.Command{
						Sub: complete.Commands{
							"none": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"verbose": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"debug": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"filelogging": complete.Command{
						Sub: complete.Commands{
							"enable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"disable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"startuptimeout": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"loadbeta": complete.Command{
						Sub: complete.Commands{
							"enable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"disable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"cpyversion": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"usercanupdate": complete.Command{
						Sub: complete.Commands{
							"yes": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"no": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"usercanextend": complete.Command{
						Sub: complete.Commands{
							"yes": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"no": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"usercanconfig": complete.Command{
						Sub: complete.Commands{
							"yes": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"no": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"colordocs": complete.Command{
						Sub: complete.Commands{
							"enable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"disable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"tooltipdebuginfo": complete.Command{
						Sub: complete.Commands{
							"enable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"disable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"routes": complete.Command{
						Sub: complete.Commands{
							"enable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"disable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"port": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"coreapi": complete.Command{
								Sub: complete.Commands{
									"enable": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
									"disable": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
								},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"agent": complete.Command{
						Sub: complete.Commands{
							"enable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"disable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"policy": complete.Command{
								Sub: complete.Commands{
									"readonly": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
									"ask": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
									"auto": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
								},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"engine": complete.Command{
								Sub: complete.Commands{
									"ironpython": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
									"cpython": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
								},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"skills": complete.Command{
								Sub: complete.Commands{
									"enable": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
									"disable": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
								},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"sessionstart": complete.Command{
								Sub: complete.Commands{
									"user": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
									"auto": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
								},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"recordingstart": complete.Command{
								Sub: complete.Commands{
									"user": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
									"auto": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
								},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"reckless": complete.Command{
								Sub: complete.Commands{
									"enable": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
									"disable": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
								},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"lock": complete.Command{
								Sub: complete.Commands{
									"enabled": complete.Command{
										Sub: complete.Commands{
											"true": complete.Command{
												Sub: complete.Commands{},
												Flags: complete.Flags{
													"--log": complete.PredictNothing,
												},
											},
											"false": complete.Command{
												Sub: complete.Commands{},
												Flags: complete.Flags{
													"--log": complete.PredictNothing,
												},
											},
										},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
									"policy": complete.Command{
										Sub: complete.Commands{
											"readonly": complete.Command{
												Sub: complete.Commands{},
												Flags: complete.Flags{
													"--log": complete.PredictNothing,
												},
											},
											"ask": complete.Command{
												Sub: complete.Commands{},
												Flags: complete.Flags{
													"--log": complete.PredictNothing,
												},
											},
											"auto": complete.Command{
												Sub: complete.Commands{},
												Flags: complete.Flags{
													"--log": complete.PredictNothing,
												},
											},
										},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
									"engine": complete.Command{
										Sub: complete.Commands{
											"ironpython": complete.Command{
												Sub: complete.Commands{},
												Flags: complete.Flags{
													"--log": complete.PredictNothing,
												},
											},
											"cpython": complete.Command{
												Sub: complete.Commands{},
												Flags: complete.Flags{
													"--log": complete.PredictNothing,
												},
											},
										},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
									"skills": complete.Command{
										Sub: complete.Commands{
											"true": complete.Command{
												Sub: complete.Commands{},
												Flags: complete.Flags{
													"--log": complete.PredictNothing,
												},
											},
											"false": complete.Command{
												Sub: complete.Commands{},
												Flags: complete.Flags{
													"--log": complete.PredictNothing,
												},
											},
										},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
									"reckless": complete.Command{
										Sub: complete.Commands{
											"true": complete.Command{
												Sub: complete.Commands{},
												Flags: complete.Flags{
													"--log": complete.PredictNothing,
												},
											},
											"false": complete.Command{
												Sub: complete.Commands{},
												Flags: complete.Flags{
													"--log": complete.PredictNothing,
												},
											},
										},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
									"sessionstart": complete.Command{
										Sub: complete.Commands{
											"user": complete.Command{
												Sub: complete.Commands{},
												Flags: complete.Flags{
													"--log": complete.PredictNothing,
												},
											},
											"auto": complete.Command{
												Sub: complete.Commands{},
												Flags: complete.Flags{
													"--log": complete.PredictNothing,
												},
											},
										},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
									"recordingstart": complete.Command{
										Sub: complete.Commands{
											"user": complete.Command{
												Sub: complete.Commands{},
												Flags: complete.Flags{
													"--log": complete.PredictNothing,
												},
											},
											"auto": complete.Command{
												Sub: complete.Commands{},
												Flags: complete.Flags{
													"--log": complete.PredictNothing,
												},
											},
										},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
								},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"unlock": complete.Command{
								Sub: complete.Commands{
									"enabled": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--all": complete.PredictNothing,
											"--log": complete.PredictNothing,
										},
									},
									"policy": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--all": complete.PredictNothing,
											"--log": complete.PredictNothing,
										},
									},
									"engine": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--all": complete.PredictNothing,
											"--log": complete.PredictNothing,
										},
									},
									"skills": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--all": complete.PredictNothing,
											"--log": complete.PredictNothing,
										},
									},
									"reckless": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--all": complete.PredictNothing,
											"--log": complete.PredictNothing,
										},
									},
									"sessionstart": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--all": complete.PredictNothing,
											"--log": complete.PredictNothing,
										},
									},
									"recordingstart": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--all": complete.PredictNothing,
											"--log": complete.PredictNothing,
										},
									},
								},
								Flags: complete.Flags{
									"--all": complete.PredictNothing,
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"telemetry": complete.Command{
						Sub: complete.Commands{
							"enable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"disable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"utc": complete.Command{
								Sub: complete.Commands{
									"yes": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
									"no": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
								},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"file": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"server": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"hooks": complete.Command{
								Sub: complete.Commands{
									"yes": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
									"no": complete.Command{
										Sub: complete.Commands{},
										Flags: complete.Flags{
											"--log": complete.PredictNothing,
										},
									},
								},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"apptelemetry": complete.Command{
						Sub: complete.Commands{
							"enable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"disable": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"flags": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
							"server": complete.Command{
								Sub: complete.Commands{},
								Flags: complete.Flags{
									"--log": complete.PredictNothing,
								},
							},
						},
						Flags: complete.Flags{
							"--help": complete.PredictNothing,
							"--log":  complete.PredictNothing,
						},
					},
					"outputcss": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"seed": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--lock": complete.PredictNothing,
							"--log":  complete.PredictNothing,
						},
					},
					"seedshippeddefaults": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"reset": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--dryrun": complete.PredictNothing,
							"--log":    complete.PredictNothing,
						},
					},
					"enable": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
					"disable": complete.Command{
						Sub: complete.Commands{},
						Flags: complete.Flags{
							"--log": complete.PredictNothing,
						},
					},
				},
				Flags: complete.Flags{
					"--help": complete.PredictNothing,
					"--log":  complete.PredictNothing,
				},
			},
			"doctor": complete.Command{
				Sub: complete.Commands{},
				Flags: complete.Flags{
					"--dryrun":          complete.PredictNothing,
					"--force":           complete.PredictNothing,
					"--help":            complete.PredictNothing,
					"--keep-config":     complete.PredictNothing,
					"--keep-extensions": complete.PredictNothing,
					"--list":            complete.PredictNothing,
				},
			},
		},
		Flags: complete.Flags{
			"--debug":   complete.PredictNothing,
			"--help":    complete.PredictNothing,
			"--usage":   complete.PredictNothing,
			"--verbose": complete.PredictNothing,
			"--version": complete.PredictNothing,
		},
	}
	complete.New("pyrevit", pyrevit).Run()
}
